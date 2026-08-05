---
type: Design
title: Scrob TV Source Replacement
description: Approved replacement of Trakt with a self-hosted Scrob list and Plex-scrobbled progress while retaining backend-owned TMDB enrichment and guarded Sonarr/Plex destinations.
tags:
  - tv
  - scrob
  - plex
  - sonarr
  - tmdb
  - migration
timestamp: 2026-08-05T00:00:00Z
version: 1.0.0
---

# Status

Approved by the operator on 2026-08-05.

This design supersedes
[TV Plex Watchlist Convergence](2026-08-05-tv-plex-watchlist-convergence-design.md)
and the Trakt source assumptions in earlier TV designs. It preserves the
existing Mongo generation-retention rules, TMDB provider semantics,
Plex-library read-only boundary, deterministic worker planning, and guarded
Sonarr/Plex destination workflow.

Trakt is no longer an acceptable runtime dependency. Creating a new Trakt API
application requires a paid account, and the production application's
authenticated watchlist, progress, and activity reads all return HTTP `403`.
The failed Trakt rollout heartbeat was deleted after this decision so it cannot
resume the abandoned deployment.

# Decision

Deploy a pinned self-hosted [Scrob](https://github.com/ellite/scrob) instance
and create one dedicated Scrob list whose immutable numeric ID is configured as
the TV Watchlist source. Scrob replaces Trakt only as the operator-editable
membership and watched-progress authority:

- the dedicated Scrob TV Watchlist is the desired membership source;
- Plex library/history synchronization into Scrob provides automatic watched
  progress;
- Scrob Next Up identifies actively watched shows;
- playback outside Plex does not need automatic progress ingestion.

The watchlist backend continues to own TMDB schedules, exact external identity
validation, Poland provider observations, lifecycle reduction, complete
immutable generations, and the worker export. The existing worker remains the
only component allowed to change Sonarr or Plex Watchlist.

Scrob's direct Radarr/Sonarr integration, Plex-Watchlist-to-arr automation, and
Plex Watchlist push are disabled. Scrob is a source, not a competing
destination planner.

# Authority And Desired State

Define these exact-identity sets:

```text
W = shows in the configured dedicated Scrob TV Watchlist
C = shows returned by Scrob Next Up
L = shows in the configured live Plex TV library
A = shows with at least one regular season available on a configured owned service

desired Plex Watchlist = L union ((W union C) intersect A)
```

`W`, `C`, and `A` are backend-published facts. The worker collects `L` and the
current Plex Watchlist live. A Plex-library row is direct evidence that the
operator can watch the show and is desired regardless of TMDB provider state.
A Scrob-derived candidate outside the Plex library must pass the any-regular-
season availability rule before the worker may add it to Plex Watchlist.

The dedicated Scrob list is the only editable desired-TV list after cutover.
Plex Watchlist becomes a reconciled destination. Exact Plex Watchlist rows
outside the complete desired set may be removed under the existing report-first
volume gates, including rows originally added manually. Missing, conflicting,
or ambiguous identities are always preserved.

# Scrob Boundary

## Deployment

Use a pinned Scrob release or image digest; never deploy an unpinned `latest`
image. The initial evaluated version is `v1.52.1`. Scrob uses its own
PostgreSQL storage and persistent volume and must have a separate restricted
backup from MongoDB and worker SQLite.

The current production host has one CPU, 2 GiB RAM, and approximately 5.7 GiB
free disk. Deploy Scrob dark with explicit resource observation before adding
it to the production dependency chain. If Scrob cannot coexist without
degrading the API or worker health gates, move it to another LAN host rather
than weakening production limits.

Disable public registration after the operator account and dedicated list are
created. Store the Scrob API key and Plex token only in mode-`0600` host
configuration. Do not place either value in Git, Mongo documents, reports,
logs, CI, or worker exports.

## Enabled Scrob Features

- Plex library pull.
- Plex completed-watch-history pull.
- Automatic pull at Scrob's supported interval.
- Plex webhooks only when Plex Pass is available; polling remains the required
  automatic baseline.
- Dedicated Scrob TV Watchlist editing through the Scrob UI/PWA.
- Scrob history and Next Up calculation.

## Disabled Scrob Features

- Direct Sonarr writes.
- Direct Radarr writes.
- Plex Watchlist push.
- Plex Watchlist to Sonarr/Radarr automation.
- Trakt live synchronization.
- Simkl or MDBList as another desired-state authority.

# Backend Scrob Read Contract

The backend authenticates with Scrob's `X-Api-Key` header and reads only:

| Scrob route | Use |
|---|---|
| `GET /lists/{configured-list-id}` | Complete dedicated TV Watchlist membership. |
| `GET /history?page=N&page_size=100&type=episode` | Fully paginated completed episode history. |
| `GET /history/next-up?include_hidden=true` | Complete active-show/next-episode set. |

Do not use `GET /history/continue-watching` as the catalog-progress source. Its
current implementation is capped at 20 items and would silently violate the
complete-generation contract.

The configured list must exist, belong to the API-key user, and contain a
complete response. Ignore non-series list items. A missing list, unauthorized
response, malformed payload, duplicate source identity, pagination mismatch,
or nonpositive identity rejects the candidate and preserves the previous
published generation.

Scrob does not expose a Trakt-style global activity cursor. The adapter
therefore records and compares source heads before and after a full collection:

- list ID, list `updated_at`, item count, and exact membership hash;
- history total count plus newest completed-event identity and timestamp;
- complete Next Up identity hash.

The backend re-reads those heads after collection. Any difference rejects the
candidate as a source race. A lightweight head poll may request a full
generation when the fingerprint changes; a scheduled full generation still
runs every six hours. Unchanged head polls do not publish duplicate
generations.

# Identity And Progress

## Shows

TMDB show ID is the required source identity because Scrob list/history media
rows expose it and the backend already enriches through TMDB. The backend reads
TMDB external IDs to obtain TVDB and IMDb identities. TVDB remains mandatory
for a Sonarr action. A missing or conflicting TVDB mapping blocks that show's
destination mutation; title/year matching never authorizes a write.

Scrob's internal media/list-item IDs are operational references only. They are
not exported as canonical media identities and are not used to match Sonarr or
Plex.

## Episodes

Completed episode identity is the tuple:

```text
(show TMDB ID, regular season number, episode number)
```

TMDB supplies the schedule and optional episode ID. TVDB episode identity is
advisory where available. Duplicate Scrob plays for the same episode collapse
to one completed state while preserving the latest known watched timestamp.
An unknown historical timestamp remains explicitly unknown; migration must not
invent one.

Season zero and specials do not create membership, Continue Watching, selected
season, provider eligibility, or a Sonarr action.

## Continue Watching

A show belongs to `C` when the complete Scrob Next Up result supplies an aired
regular next episode for a show with completed regular-episode history. The
backend cross-checks that result against the collected history and TMDB
schedule. An unstarted show is not Continue Watching. A caught-up show leaves
`C` until an aired regular next episode exists.

Mid-episode playback position is useful Scrob UI state but is not required by
the watchlist backend contract. Completed Plex plays are the authoritative
baseline.

# Source-Neutral TV Generation

Introduce schema version 3 rather than retaining Trakt-shaped field names.
Each show publishes explicit source facts:

```text
sourceMembership: {
  scrobWatchlist,
  scrobNextUp
}
```

The generation uses TMDB/TVDB/IMDb identities and season/episode positions,
not required Trakt show or episode IDs. The manifest records Scrob list,
history, and Next Up counts plus matching before/after source fingerprints.
Public browse/detail objects replace `traktStatus` and
`inTraktWatchlist` with source-neutral lifecycle and membership fields.

Schema-v2 generations remain immutable during transition and continue to be
protected by the existing retention planner. A schema-v3 candidate publishes
only after complete source collection, identity/schedule validation, TMDB
enrichment, lifecycle reduction, staging, and manifest publication succeed.
Any failure keeps the prior pointer readable.

The existing inclusive seven-day and 48-generation retention bounds remain
unchanged. Scrob's PostgreSQL storage is outside Atlas capacity accounting and
has its own retention/backup policy.

# Availability And Destination Rules

Provider availability remains scoped to Poland (`PL`) and configured owned
provider IDs. Rent and buy offers do not count.

For Plex Watchlist eligibility, inspect all regular seasons:

- `available`: at least one regular season has a current owned-provider offer;
- `confirmed_unavailable`: every usable regular season is confirmed
  unavailable;
- `uncertain`: none is available and at least one is `unknown` or `stale`, or
  no usable regular-season observation exists.

Any available regular season is sufficient for Plex Watchlist. Specials never
affect availability. Uncertainty fails closed: do not add a row and preserve an
existing exact row.

Sonarr continues to use its independently selected regular season:

- Season 1 for an unstarted Scrob-Watchlist show;
- otherwise the Scrob Next Up season;
- otherwise the next aired numbered season after the latest fully completed
  season.

Only a selected season confirmed unavailable permits Sonarr add, monitor, and
aired/unwatched search. `unknown` or `stale` blocks new Sonarr work. No design
change authorizes Sonarr file, season, or series removal.

# Writer Isolation And Safety

The worker is the sole Sonarr and Plex Watchlist writer. Scrob has no
destination credentials or push flags. The backend remains source/read-model
only and does not call Sonarr or mutate Plex.

Planning stays deterministic and side-effect free. A missing, stale, malformed,
incapable, or raced Scrob generation; incomplete live Plex/Sonarr collection;
duplicate identity; or provider uncertainty blocks the relevant mutation.

Plex convergence remains bounded:

1. report the complete desired/current difference;
2. order additions before removals, then by positive TVDB ID;
3. apply at most 50 Plex Watchlist mutations and 25 removals per fresh run;
4. record each successful action immediately;
5. re-collect every source and destination before the next batch; and
6. require a final report-only run containing only keep/skip/preserve results.

Effective apply still requires `TV_SYNC_ENABLED=true`, host
`TV_SYNC_APPLY=true`, an explicit `--apply`, a fresh capable generation, exact
identities, and all history/library/deletion switches false.

# Migration From Retained Trakt State

The verified production Mongo dump and current retained generation are the
migration source because live Trakt reads are unavailable.

Create a one-time importer that:

1. reads the retained current generation without private-title output;
2. maps active Trakt Watchlist membership into the dedicated Scrob list;
3. maps completed regular episodes into Scrob history;
4. preserves known timestamps and represents unknown timestamps as unknown;
5. excludes specials and malformed or uncertain identities;
6. records redacted input, accepted, skipped, duplicate, and error counts; and
7. is idempotent when repeated.

Do not delete or alter retained schema-v2 generations during import. Before
cutover, compare exact redacted identity sets and completed-episode counts
between the retained generation and Scrob. Every unexplained loss, duplicate,
or identity conflict blocks cutover.

# Rollout

1. Keep production in its current no-Trakt-sync hold; make no new Trakt call or
   rollout attempt.
2. Deploy pinned Scrob dark with destination integrations disabled and verify
   its database backup/restore path.
3. Create the operator account and dedicated TV Watchlist; disable registration.
4. Connect Plex pull/history ingestion and verify automatic completed-play
   collection without logging private media.
5. Import retained Trakt membership/history and reconcile exact redacted
   counts.
6. Deploy the backend Scrob adapter and schema-v3 support with destination
   apply disabled.
7. Run shadow full generations until source fingerprints, identities, TMDB
   schedules, provider observations, Mongo retention, and capacity pass.
8. Cut readers and worker parsing to schema v3 while retaining report-only
   mode.
9. Review the complete Plex/Sonarr report and then use the existing supervised
   bounded adoption/apply/convergence stages.
10. Observe at least 24 hours of scheduled Scrob pulls and backend generations.
11. After the rollback window, remove Trakt OAuth routes, hosted services,
    options, secrets, protected connection collection, and now-unused
    data-protection key-ring dependency.

If a rollout gate fails, disable destination apply, preserve Scrob/Postgres,
Mongo, worker SQLite, exact release, and redacted count evidence, then restore
the previous API/worker release in read-only mode. Do not treat a Scrob error as
an empty list or remove destinations from a failed source read.

# Validation

Automated tests must prove:

- configured Scrob list ownership and complete series-only membership;
- API-key authentication without credential logging;
- complete history pagination and rejection of page/count drift;
- use of uncapped Next Up rather than capped Continue Watching;
- before/after source-fingerprint race rejection;
- duplicate plays collapse to one completed episode;
- unknown watched timestamps remain unknown;
- specials do not affect membership, progress, availability, or Sonarr;
- schema-v3 generation publication is publish-last and failure preserves the
  previous pointer;
- source-neutral browse/detail/status and worker export fields contain no
  required Trakt identity;
- any-season provider availability drives Plex eligibility;
- Scrob Next Up drives selected-season Sonarr policy without changing deletion
  prohibitions;
- Plex-library-only shows remain desired;
- provider uncertainty preserves existing exact Plex rows and adds nothing;
- manually added exact Plex rows outside the complete desired set are handled
  only through the bounded removal workflow;
- Scrob has no configured Sonarr/Radarr/Plex-Watchlist push capability;
- retained Trakt import is idempotent and count-reconciled;
- 48-generation/seven-day retention remains valid for mixed schema-v2/v3
  history; and
- movie synchronization and all existing no-library/no-file-deletion gates
  remain unchanged.

# Non-Goals

- Automatic progress ingestion from Netflix, Max, or other streaming apps.
- Using Simkl, MDBList, or another cloud tracker as an authority.
- Allowing Scrob to write Sonarr, Radarr, or Plex Watchlist.
- Plex library mutation.
- Sonarr file, season, or series deletion.
- Android TV feature work.
- Replacing the existing movie source or movie worker.

