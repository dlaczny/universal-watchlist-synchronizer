---
type: Data Model
title: TV Show
description: Immutable schema-v3 Scrob TV show, episode progress, lifecycle, identity, and provider semantics.
tags:
  - tv
  - data-model
  - lifecycle
timestamp: 2026-08-14T00:00:00Z
version: 1.2.0
---

# Identity And Membership

The public TV item ID is `tv-tmdb-{tmdbId}`. A positive TMDB show ID is the
required schema-v3 source identity; TVDB and IMDb are supporting exact
identities. TVDB remains required for a Sonarr mutation. `identityStatus` is
`verified`, `missing`, or `conflict`. `verified` requires a positive TVDB ID;
`missing` requires no TVDB ID. `conflict` retains the positive source TVDB ID
as audit evidence but is never mutation authority. `legacy_unresolved` is
schema-v2-only and invalid in a schema-v3 generation. Title/year matching is
never mutation authority.

Each schema-v3 show has source-neutral `lifecycleState`, `sourceStatus`, and:

```text
sourceMembership: { scrobWatchlist, scrobNextUp }
```

Scrob's internal media and list-item IDs are not canonical and do not cross the
public or worker boundary. Each show belongs to exactly one immutable
generation. Its manifest records coherent before/after Scrob fingerprints,
list/history/Next Up counts, hashes, lifecycle event references, and a
publish-last pointer. Browsers and exports resolve one current generation,
never an in-progress staging set.

# Progress And Seasons

`airedEpisodes` and `completedEpisodes` are totals across regular TMDB schedule
positions. Numbered seasons contain ordered episode progress with positive
TMDB episode ID, positive season and episode numbers, optional TVDB episode
ID, title, air time, watched flag, and nullable watched time.
`lastWatchedEpisode` and `nextEpisode` are schedule-joined regular episodes;
they are nullable and are never inferred from title matching.

Specials and season zero do not enter schema-v3 regular seasons. They do not
contribute to membership, progress totals, next/last episode, provider claims,
or destination decisions. Retained schema-v2 special identities remain
immutable migration/rollback evidence only.

# Lifecycle

| Stored value | Source-neutral meaning |
|---|---|
| `active` | Current source membership or unfinished aired progress. |
| `caught_up` | Current source row with no aired unwatched regular episode. |
| `source_removed` | Absent after two scheduled complete confirmations. |
| `terminal_cleanup_pending` | Parsed compatibility state; not a cleanup authorization. |
| `retired_terminal` | Retained terminal state; not a destination command. |

Events are `added`, `caught_up`, `source_removed`, or `reactivated`; each has a
stable ID and canonical predicate hash. `reactivated` is an event only.
`source_removed` means source absence, not that a show ended, was cancelled, or
may be removed from Sonarr, Plex Watchlist, or Plex library.

# Provider Availability

Provider observations are per regular season for region `PL` and have state
`available`, `confirmed_unavailable`, `unknown`, or `stale`. Offers carry a
stable TMDB provider ID, provider name, category (`flatrate`, `free`, `ads`,
`rent`, or `buy`), and optional artwork. `unknown` and `stale` are uncertainty,
never a negative availability claim.

`anyRegularSeasonAvailability` aggregates regular seasons only:

- `available` when any regular season is available;
- `confirmed_unavailable` when at least one usable regular season exists and
  every one is confirmed unavailable; or
- `uncertain` otherwise, including no usable regular-season observation.

# Version Boundary

Normal browse, detail, public status, and destination export accept only a
valid current schema-v3 generation. A schema-v2 current pointer returns a
stable redacted `503` instead of being translated into schema v3. Retained
schema-v2 rows remain readable by backend persistence for rollback and the
one-time migration workflow; they cannot drive new destination mutations.

# Links

- [TV Sync Read Model](../architecture/tv_sync_read_model.md)
- [Availability States](availability_states.md)
- [Scrob TV Source Replacement](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
