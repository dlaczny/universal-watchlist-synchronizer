---
type: Architecture
title: TV Sync Read Model
description: Scrob-sourced TV generations, per-season Polish provider observations, and the source-neutral destination contract.
tags:
  - tv
  - scrob
  - mongodb
  - read-model
timestamp: 2026-09-01T00:00:00Z
version: 2.0.0
---

# Source And Publication Boundary

`Trakt:Enabled` replaces Scrob with [Trakt](../integrations/trakt_source.md) as the
source. The rest of this document applies to both; Scrob request details apply
only to Scrob.

Scrob is the active repository runtime TV source and schema v3 is the only
normal public and worker contract. The separately recorded production rollout
may remain under its rollback hold until later operational tasks complete;
that hold does not restore Trakt as a repository runtime dependency. The
retained schema-v2 generations, protected Trakt collection, and historical
evidence remain available for migration and rollback only.

The backend-owned TV read model remains non-destructive. Scrob's configured
dedicated list supplies membership, its completed
episode history supplies watched progress, and its Next Up result supplies
active-show progress. TMDB supplies schedules, exact-ID metadata, and Poland
(`PL`) provider observations for each regular season. MongoDB stores bounded
immutable TV generations and a pointer to the current published generation.
Clients and the worker read that published generation only.

The backend authenticates to Scrob with `X-Api-Key` and reads only these source
routes: `GET /lists/{configured-list-id}`, fully paginated
`GET /history?page=N&page_size=100&type=episode`, and
`GET /history/next-up?include_hidden=true`. It must not use capped
`GET /history/continue-watching`. The configured list must belong to the API
key user; non-series items are ignored. A missing or unauthorized list,
malformed payload, duplicate or nonpositive identity, history page/count drift,
or incomplete Next Up result rejects the candidate.

The legacy `mutationCapable=false` field remains false for compatibility; it is
not a destination permission or a cleanup permission. Schema-v3 is the only
normal public and worker export contract. Schema-v2 is internal persistence
evidence only for protected rollback and migration workflows; it is never a
normal public response, worker input, or destination-mutation authority.
Schema-v3 publishes
source-neutral `scrobWatchlist` and `scrobNextUp` membership facts. Its
destination capability is true only for a valid, published generation with no
manifest validation failures. Stable envelope blockers remain
`tv_generation_not_valid`, `tv_generation_unpublished`, and
`tv_generation_validation_failed`.

Legacy backend/worker Plex episode-history ingestion and any Scrob, Trakt, or
Plex history write remain prohibited, as do Plex-library mutation and Sonarr
file/season/series removal. Scrob's configured read-only Plex
completed-watch-history pull is approved and required for automatic progress;
it is a Scrob-side source collection, not a backend or worker Plex-history
operation. Scrob destination writes are prohibited. Internal TV generation
retention is a storage-lifecycle boundary only: it grants no destination,
history, or cleanup permission and changes none of those switches. Destination
collection is disabled by default; a real worker destination write additionally
needs both the host apply gate and a per-run `--apply` request.

# Publication Flow

```text
current published generation validation
  -> mandatory generation retention
  -> Scrob list + paginated history + Next Up + prior generation
  -> TMDB schedules and exact-ID enrichment
  -> lifecycle reduction and validation
  -> staged MongoDB generation
  -> immutable manifest published last
  -> best-effort generation retention
  -> browse/detail/status/export readers
```

The TV coordinator lease covers both retention passes and publication. The
mandatory pass runs after the repository has loaded and validated the current
published generation, but before Scrob or TMDB source collection, or staging.
Failure therefore publishes and stages nothing. After
durable publication, a best-effort pass reclaims the generation that may have
just crossed a bound; its failure or cancellation is deferred and cannot turn
the successful publication into a failed result. The next sync retries
retention in its mandatory pre-stage pass.

The source catalog is the union of the configured Scrob-list membership,
completed regular-episode history, Scrob Next Up, and rows retained by the
previous generation. Before and after full collection, the adapter compares
the list ID, `updated_at`, item count, membership hash, history total/newest
event, and Next Up identity hash. Any source-head difference is a source race:
the candidate is rejected instead of publishing a mixed snapshot. Any source,
identity, schedule, pagination, or fingerprint failure stages and publishes
nothing; the previous published pointer remains readable.

The hosted service polls the Scrob source fingerprint every five minutes and
runs a scheduled full generation every six hours. A changed fingerprint may
request a full generation; an unchanged poll does not publish a duplicate.
With Trakt, the activity cursor answers the poll when nothing changed.

# Generation Retention

The current published generation is always protected, even if it is older than
the age bound or would otherwise exceed the count bound. Noncurrent
`scheduled_full` and `activity_full` generations share one inclusive seven-day
age window and one limit of 48 total retained generations, including current.
Within that window, retention is deterministic by newest `publishedAt` and
then generation ID. A noncurrent manifest at exactly the seven-day boundary is
retained when capacity remains.

For an expired manifested generation, deletion is acknowledged and child-first:
`tv_shows` generation rows, then `tv_lifecycle_events`, then its
`tv_sync_manifests` manifest. The published pointer is re-read before any
delete, and a changed pointer, an overlapping retention plan, or an
unacknowledged delete fails closed. Only orphan generation IDs matching the
exact production shape `^tv-[0-9]{17}-[0-9a-f]{32}$` can be reclaimed, and only
after the inclusive 24-hour grace boundary. Orphan show rows and lifecycle
events are deleted; there is no orphan manifest to remove.

Legacy `tv_shows` rows and malformed or uncertain physical generation
identities are never auto-deleted. A malformed manifest or published pointer
fails the mandatory pass closed before deletion. These safeguards keep internal
storage retention separate from every destination, history, and content-cleanup
permission.

# Lifecycle, Identity, And Availability

The persistent lifecycle states are `active`, `caught_up`, `source_removed`,
`terminal_cleanup_pending`, and `retired_terminal`. In Phase 1 only the first
three may be published. Source removal requires two scheduled complete
confirmations; activity-triggered generations do not advance that confirmation.
`reactivated` is an immutable event, not a stored state.

TMDB observations are regional and use stable provider IDs. A successful PL
response becomes `available` or `confirmed_unavailable`. An upstream provider
failure is never represented as unavailable: it publishes `stale` where a
previous observation can be retained, otherwise `unknown`.

TVDB is the canonical Sonarr identity. A missing, nonpositive, or conflicting
TVDB ID is a fail-closed per-show blocker (`identity_missing_tvdb` or
`identity_conflict`); title/year matching may not authorize a Sonarr or Plex
Watchlist action. Plex may use an exact TMDB or IMDb GUID only after the
backend-verified identity maps it to the same TVDB show.

# Reversible Destination Semantics

The backend publishes desired state; the worker independently collects live
Sonarr, Plex Watchlist, Plex TV-library, and SQLite ownership state before it
plans or applies anything. The worker considers regular numbered seasons only:

- An unstarted show selects Season 1.
- Otherwise it selects Scrob Next Up's season, or the next numbered
  season after the latest fully watched season if that season already has an
  aired episode.
- If no selected season exists, an existing Sonarr series is retained as-is;
  no unknown future season is added or searched.

The selected season's own PL observation is authoritative for Sonarr. Only a
selected season confirmed unavailable permits Sonarr add, selected-season
monitor, and aired/unwatched episode search. `unknown` and `stale` are not
proof of unavailability and block new Sonarr work.

For Plex Watchlist, the worker applies the complete exact-identity formula:

```text
desired Plex Watchlist = L union ((W union C) intersect A)
```

`W` is the configured Scrob list, `C` is Scrob Next Up, `L` is the live Plex TV
library, and `A` means that any regular season is available on a configured
owned PL provider. Any available regular season is sufficient for Plex;
specials never count. This any-season Plex rule never changes Sonarr's
independently selected-season rule. Provider uncertainty preserves an existing
exact Plex Watchlist row and blocks a new add. When the complete desired state
excludes a show, the worker can remove only an exactly identified Plex row
through the existing bounded report-first workflow.

In the current Plex identity model, a positive TVDB GUID is mutation authority;
known TMDB or IMDb GUIDs are conflict checks and title matching never grants
authority. A nonblank live-library title is discovery input only, and Plex
Discover must return one show whose GUID evidence is compatible with that
TVDB-anchored identity before an add. Missing or conflicting evidence,
duplicate rows, and ambiguous results are preserved and cannot authorize an
add or removal. A future-dated generation is not fresh and cannot authorize
destination writes.

One fresh effective-apply run attempts at most 50 Plex mutations, including at
most 25 removals, with additions first and positive TVDB order inside each
action class. A successful applied batch returns exit code `4`; a partial
action failure returns `2`. Either state requires complete source and
destination recollection before another batch. Apply mode cannot be the
convergence certificate; a final report-only run must contain only `keep`,
`skip`, and `preserve` decisions.

Every report-only, adoption, and apply run holds one 20-minute renewable SQLite
run lease across collection, planning, policy, execution, reporting, and run
state. Acquisition, renewal, expiry reclaim, and release are transactional
compare-and-set operations bound to the exact per-run owner and cryptographic
token. An unexpired lease is never stolen; an expired lease cannot be renewed,
and its prior owner cannot release a later lease. Boundary clients are
constructed only after acquisition. The worker renews after collection, before
execution, immediately before every external mutation, and again before every
state effect. Each completed or failed audit and its ownership addition or
removal use one guarded atomic audit-and-ownership transaction that re-verifies
the exact unexpired owner and token. A concurrent run returns the stable
`tv_run_lease_unavailable` blocker without collecting sources, constructing
boundary clients, touching destinations, or creating normal run/action state.
If the lease is lost after a run row is created, execution stops without
claiming further action success, the cryptographically associated run alone is
closed as failed, and a redacted controlled report returns
`tv_run_lease_lost`. The next run must recollect every boundary.

If an external mutation returns success but its guarded atomic state effect
cannot be persisted, the action is `uncertain_effect`; no ownership or failed
audit is guessed, every remaining mutation is blocked, and exit code `4`
requires complete recollection. An ordinary boundary failure before a confirmed
effect may be recorded as failed under the still-live lease and processing may
continue. Expired reclaim assigns `lease_lost` only to a predecessor claim whose
run was actually still running; a completed run and its terminal reason remain
unchanged. Initial `tv_run_lease_unavailable` contention preserves the existing
TV heartbeat so the healthy owner continues to represent shared health.

Every decision is replayable supervised evidence: exact identity outcome;
library, Scrob Watchlist, Scrob Next Up, and exact current Plex-presence flags;
aggregate regular-season availability; selected-season provider availability;
planned action and reason; and execution status. This includes explicit Sonarr
keep/skip/preserve evidence for provider-available no-ops and safe evidence for
every backend, live-only, or opaque row. Reports contain redacted stable errors
plus planned-action, reason, and execution-status counts. Each report uses a
unique non-secret report ID made from a microsecond timestamp and random nonce;
JSON and Markdown are deterministically ordered and published by atomic replace.
Titles, credentials, raw payloads, and lease owner/token values remain excluded.

An existing exact-TVDB Sonarr row is an adoption candidate, not automatically
worker-owned. After a report review, a separately armed adoption run records
`manual` origin without changing monitoring. Worker-created rows have
`worker` origin. Neither origin authorizes Sonarr removal in this release.
While the adoption gate is armed, all ordinary Sonarr and Plex mutations are
skipped; the run can only record reviewed adoption candidates and their audit.

# Reader And Worker Contract

`GET /api/watchlist` and detail reads are served from the one published TV
generation. `collection=all` includes movies plus active TV rows only;
`collection=tv` defaults to active and accepts the TV lifecycle filters
documented in [Backend API](../apis/backend_api.md).

`GET /api/export/tv/sync-state` is source-neutral schema version
3. Schema-v3 is the only normal public and worker export contract. Schema-v2
is internal persistence evidence only for protected rollback and migration
workflows; the endpoint rejects a schema-v2 current generation, and schema-v2
must never drive a destination mutation. No export is a Sonarr command stream.
The worker rejects an incapable, stale,
malformed, duplicate, raced, or credential-shaped payload and reports without
destination writes. It records each successful reversible action immediately,
then re-collects live state on a later run rather than replaying an old plan.

# Links

- [Scrob TV Source Replacement](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
- [Scrob TV Source Implementation Plan](../superpowers/plans/2026-08-05-scrob-tv-source-replacement.md)
- [Trakt Integration (Historical)](../integrations/trakt.md)
- [TV Show](../data_models/tv_show.md)
- [TV Sync Operations](../runbooks/tv_sync_operations.md)
- [TV Integration Rollout](../reports/tv_integration_rollout.md)
- [Approved TV Design](../superpowers/specs/2026-07-13-tv-show-integration-design.md)
