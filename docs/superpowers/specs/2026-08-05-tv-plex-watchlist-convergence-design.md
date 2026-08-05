---
type: Design
title: TV Plex Watchlist Convergence
description: Approved rules for reconciling Plex Watchlist from Trakt Watchlist, Trakt Continue Watching, owned-service availability, and the Plex TV library.
tags:
  - tv
  - trakt
  - plex
  - watchlist
  - availability
  - reconciliation
timestamp: 2026-08-05T00:00:00Z
version: 1.0.0
---

# Status

Superseded on 2026-08-05 by
[Scrob TV Source Replacement](2026-08-05-scrob-tv-source-replacement-design.md).
The production Trakt API application can no longer provide the complete source
reads required by this design. Retain this document as investigation evidence;
do not implement its Trakt-specific source contract.

This design supersedes the Plex Watchlist desired-state rules in
[TV Reversible Sonarr And Plex Destination Sync](2026-07-24-tv-reversible-destination-sync-design.md).
It does not change the approved Sonarr selected-season workflow, Plex-library
read-only boundary, Trakt write prohibition, or TV-generation retention rules.

The design records the operator decisions made after comparing the production
Trakt, Plex Watchlist, and Plex TV-library sets on 2026-08-05:

- use the union of Trakt Watchlist, Trakt Continue Watching, and Plex TV
  library as the source candidate set;
- consider a Trakt candidate available when any regular season is available
  on a configured owned service;
- reconcile exact Plex Watchlist rows regardless of whether the worker or the
  operator originally added them.

# Problem

The backend already publishes Trakt membership, progress, and per-season owned
provider observations, but the worker currently gates all destination planning
on active Trakt Watchlist membership. Progress-only shows therefore cannot be
added to Plex Watchlist. Plex-library membership is considered only after that
gate, so library-only shows cannot be added either. A Trakt-watchlisted show
with no selected Sonarr season receives no Plex decision.

The backend also publishes the advisory `plexWatchlistDesired` field using
Trakt membership or incomplete aired progress, while the worker ignores that
field and independently applies a narrower rule. The two components therefore
do not share one authoritative definition.

A redacted, exact-TVDB production comparison measured:

| Set | Count |
|---|---:|
| Active Trakt Watchlist | 26 |
| Trakt Continue Watching | 113 |
| Plex TV library | 41 |
| Plex Watchlist | 23 |
| Raw three-source candidate union | 144 |
| Availability-filtered desired Plex Watchlist | 84 |
| Desired rows missing from Plex Watchlist | 61 |
| Plex Watchlist rows outside the desired set | 0 |

All 41 library rows and all 23 Plex Watchlist rows had exact TVDB identities.
The mismatch was policy-driven, not caused by title or GUID matching.

The production TV generation was also stale, so the policy correctly blocked
all destination writes. A fresh, valid generation remains a rollout
prerequisite and is independent of the desired-state correction.

# Authoritative Desired State

Define the following exact-TVDB sets for one complete collection:

```text
T = active Trakt Watchlist shows
C = Trakt Continue Watching shows
L = shows in the configured Plex TV library
A = Trakt shows available on at least one configured owned service

desired Plex Watchlist = L union ((T union C) intersect A)
```

Plex-library membership is direct evidence that a show is available to the
operator and does not require a TMDB provider observation. A Trakt source
candidate must pass the owned-service availability rule before it is added.

The backend is authoritative for `T`, `C`, and `A`. The worker collects `L`
live because Plex-library state remains outside the backend TV generation. The
worker combines the backend facts with `L` and reconciles the live Plex
Watchlist to the resulting desired set.

# Trakt Source Rules

## Watchlist

A show belongs to `T` when the complete published Trakt generation says it is
currently in the Trakt Watchlist. A row retained only for lifecycle history is
not a Watchlist source candidate.

## Continue Watching

A show belongs to `C` when the complete published generation proves both:

- at least one regular episode is watched; and
- at least one aired regular episode remains unwatched.

This represents active viewing progress. An unstarted show is not Continue
Watching merely because it has aired episodes. A caught-up show leaves `C`
until a new aired episode becomes unwatched. Specials do not create or retain
Continue Watching membership.

The backend must publish explicit source-reason facts rather than requiring the
worker to infer them from a mixture of lifecycle and episode fields.

# Availability Rules

TV provider availability remains scoped to the configured region and stable
owned-provider IDs. In production the region is Poland (`PL`). Rent and buy
offers do not count as owned-service availability.

For a Trakt candidate, inspect every regular numbered season:

- `available`: at least one regular season has a current `available`
  observation from a configured owned provider;
- `confirmed_unavailable`: every regular season is
  `confirmed_unavailable`;
- `uncertain`: no regular season is `available`, and at least one regular
  season is `unknown` or `stale`, or no usable regular-season observation
  exists.

Any available regular season is sufficient, including a season other than the
Sonarr-selected season. Specials never affect availability.

Availability uncertainty fails closed:

- do not add a new Plex Watchlist row;
- preserve an existing exact Plex Watchlist row;
- report a stable uncertainty reason;
- do not reinterpret an upstream failure as confirmed unavailability.

An exact Plex-library row is desired regardless of provider state, including
`unknown`, `stale`, or `confirmed_unavailable`.

# Plex Reconciliation Rules

The worker collects the complete live Plex Watchlist and configured TV library
before planning. It then applies these rules by exact TVDB identity:

| Current state | Desired state | Decision |
|---|---|---|
| Absent | Desired | Add |
| Present | Desired | Keep |
| Present | Not desired | Remove |
| Absent | Not desired | Skip |
| Present or absent | Availability uncertain | Preserve; no mutation |
| Identity missing, conflicting, or ambiguous | Any | Preserve; no mutation |

Removal authority applies to every exact Plex Watchlist TV row, including a
row added manually. Worker ownership is audit information and is not required
for removal. A complete source row that has neither Trakt source reason nor
Plex-library membership is not desired. An exact Plex Watchlist TV row absent
from both the complete backend source catalog and the Plex library is also not
desired.

Plex library media remains strictly read-only. Adding a library-only show to
Plex Watchlist must use its exact external identity and a Plex Discover match;
the worker must not change, move, refresh, or delete the local library item.

# Contract And Component Changes

The backend schema-v2 TV export remains one immutable full-generation
envelope. Each show must expose explicit, validated worker facts sufficient to
distinguish:

- Trakt Watchlist membership;
- Trakt Continue Watching membership;
- any-regular-season owned-service availability;
- confirmed unavailability;
- uncertainty and its stable reason.

The backend remains the only Trakt and TMDB client and owns these reductions.
The worker must not call either service or implement a second interpretation
of the same facts.

The worker's Plex-library observation must retain the exact TVDB-anchored
identity and the minimum discovery metadata needed for a watchlist add.
Titles may narrow Plex Discover results but never authorize a mutation.
Exact TVDB identity, with compatible backend-verified TMDB or IMDb identities,
remains mandatory.

The Sonarr planner continues to use its independently selected season and that
season's availability. The broader any-season rule applies only to Plex
Watchlist desired state.

# Planning And Execution Safety

Planning remains deterministic and side-effect free. Every collection must be
complete before a plan can apply. A missing, malformed, incapable, or stale
backend generation; any live Plex collection error; duplicate identity; or
uncertain identity blocks the affected mutation or the full run as defined by
the existing fail-closed policy.

The raw three-source union was missing 121 rows from Plex Watchlist, but the
approved availability rule reduces the current desired difference to 61 rows.
That result is below the existing 100-action safety limit. The worker must not
silently raise or bypass that limit for a later larger difference. For bounded
and reviewable convergence:

1. report the complete desired/current difference;
2. select a deterministic bounded execution batch;
3. apply additions before removals;
4. cap one run at 50 total Plex Watchlist mutations and 25 removals;
5. record every successful action immediately;
6. re-collect all source and destination state before the next batch; and
7. converge through repeated fresh runs.

Action ordering is `add` before `remove`, then positive TVDB ID. A large
removal wave still requires the existing report review and removal-volume
safety gate; batching is not authorization to accept an implausible source
collapse.

Effective mutation continues to require:

- TV collection enabled;
- a fresh, capable backend generation;
- complete live collections;
- exact identities;
- host `TV_SYNC_APPLY=true`;
- an explicit per-run `--apply`; and
- all history, Plex-library mutation, and Sonarr deletion switches remaining
  false.

# Failure And Recovery Semantics

- A Trakt, TMDB, generation-publication, or activity-cursor failure preserves
  the prior generation and cannot create an empty desired set.
- A stale generation produces a report but no destination mutation.
- An `unknown` or `stale` provider state cannot add or remove a Trakt-derived
  Plex Watchlist row.
- A Plex Watchlist or library collection failure blocks the run; an empty
  fallback must not be treated as complete state.
- A failed action is recorded, independent later actions may be reported, and
  the next run re-collects rather than replaying an old plan.
- No failure path mutates Plex library media, writes Trakt history, or removes
  Sonarr files, seasons, or series.

# Validation

Automated tests must prove:

- a Trakt-Watchlist-only show with any available regular season is desired;
- a Continue-Watching-only show with any available regular season is desired;
- availability in a non-selected regular season is sufficient for Plex but
  does not change Sonarr's selected-season decision;
- a caught-up, non-Watchlist show leaves the desired set until new progress
  makes it Continue Watching again;
- a library-only exact show is desired and can be added without mutating the
  library;
- a library show remains desired when every provider season is unavailable;
- an unstarted show is not incorrectly classified as Continue Watching;
- specials do not affect progress or availability;
- mixed unavailable and unknown/stale season observations are uncertain;
- uncertain provider state preserves an existing row and does not add a new
  row;
- an exact manually added, no-longer-desired Plex Watchlist row is removed;
- an ambiguous or unidentified Plex row is preserved;
- a stale generation and every incomplete live collection produce no writes;
- more than 100 differences converge in deterministic batches of at most 50
  mutations and at most 25 removals; and
- a second fresh run after convergence contains only keep/skip/preserve
  decisions.

# Production Rollout

Production rollout must not begin until Trakt can publish a fresh generation.
The existing rollback hold and deploy scheduler state must be resolved through
[TV Sync Operations](../../runbooks/tv_sync_operations.md), not bypassed for
this feature.

After implementation and full CI:

1. deploy the exact validated SHA with TV destination apply disabled;
2. obtain and verify one fresh protected TV generation;
3. run report-only and compare redacted set counts and reason counts;
4. review the complete 84-row desired set and the deterministic first batch;
5. enable one supervised exact-identity apply;
6. repeat fresh bounded runs until convergence;
7. verify Plex Watchlist cardinality and set equality by exact IDs without
   recording titles;
8. run a final report-only pass with no pending mutation; and
9. retain Plex-library, Trakt-history, and Sonarr-deletion gates as false.

The 2026-08-05 counts are investigation evidence, not a permanent expected
cardinality. Production acceptance is exact set equality using a fresh
generation and fresh Plex observations.
