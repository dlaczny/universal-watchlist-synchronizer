---
type: API
title: Export Endpoints
description: Cached backend contracts for the movie worker, schema-v3 TV destination handoff, and legacy compatibility consumers.
tags:
  - api
  - worker
  - radarr
timestamp: 2026-08-14T00:00:00Z
version: 0.5.1
---

# Complete Movie Sync State

`GET /api/export/movies/sync-state` is the production worker contract. It
returns one object:

```text
sourceSnapshotId
generatedAt
lastSuccessfulMovieSyncAt
movies[]
  tmdbId, imdbId, title, year, sourceId, metadataStatus,
  availabilityStatus, ownedServiceAvailability,
  radarrEligible, radarrEligibilityReason
watchedMovies[]
  tmdbId, imdbId, title, year, sourceId, watchedAt,
  lifecycleVersion, lifecycleEventId
```

`movies` contains the complete active Letterboxd set, including rows with
missing identity or incomplete metadata so the worker blocks unsafe plans
rather than mistaking them for removals. `watchedMovies` contains the complete
published watched set. Its stable lifecycle event ID is the cleanup
authorization; `tmdbId` remains nullable for diagnostics but a null value can
never authorize mutation.

`sourceSnapshotId` identifies the immutable manifest used for both arrays. A
worker-triggered refresh must return this same ID before the export is accepted.
Active and watched entries sharing a TMDB ID make the plan invalid.

For active rows, `radarrEligible` is true only when TMDB identity is valid,
metadata is enriched, and no configured owned service is available. Reason
values are `invalid_tmdb_id`, `metadata_not_enriched`,
`owned_service_available`, or `no_owned_service`.

`lastSuccessfulMovieSyncAt` is derived from the latest completed Plex movie
sync and is the worker freshness reference. The endpoint is read-only and does
not trigger source integrations.

# Radarr Compatibility Export

`GET /api/export/radarr/movies` returns Radarr-style rows with `id`, `imdb_id`,
`title`, `release_year`, `clean_title`, and `adult`. It filters out movies on a
[chosen streaming service](backend_api.md), movies already in Plex, rows whose source ID is not numeric, and movies
whose availability was not checked yet, so a new title is not downloaded before
the backend knows whether an owned service has it.

This endpoint is not a complete desired-state snapshot and must not drive
production removals. It remains for compatibility and source comparison.

# Sonarr Compatibility Placeholder

`GET /api/export/sonarr/tv` returns an empty array. It is a compatibility
surface, not the TV destination contract.

# Schema-Version-3 TV Sync State

`GET /api/export/tv/sync-state` resolves exactly one immutable published TV
generation and returns `404` until one exists. A retained schema-v2 current
pointer or invalid schema-v3 generation returns HTTP `503` with
`code=tv_schema_v3_generation_required`; this destination contract never
translates schema v2 into schema v3.

The top-level schema-v3 envelope contains:

```text
{
  schemaVersion, generationId, publishedAt, generatedAt, kind,
  scrobWatchlistCount, completedHistoryCount, nextUpCount,
  mutationCapable, destinationSync, healthReasons, plexHistory,
  shows, cleanupAuthorizations
}
```

`destinationSync` has exact fields `capable` and `blockers`. A response is
returned only when `capable=true`: the manifest is valid and published and has
no validation failures. This generation capability is narrower than write
authorization. `mutationCapable` remains false for compatibility, Plex history
remains incapable, and cleanup authorizations remain empty.

Each `shows[]` member uses:

```text
{
  tmdbId, tvdbId, imdbId, title, year, identityStatus,
  sourceMembership, lifecycleState, lifecycleVersion, sourceStatus,
  aired, completed, lastWatchedEpisode, nextEpisode,
  sonarrDesired, sonarrMonitoredDesired, plexWatchlistDesired,
  seasons, polandAvailability, anyRegularSeasonAvailability, blockers
}
```

`sourceMembership` has exact boolean fields `scrobWatchlist` and
`scrobNextUp`. `anyRegularSeasonAvailability` is `available` when any regular
season is available, `confirmed_unavailable` when all usable regular seasons
are confirmed unavailable, and `uncertain` otherwise.

`seasons[]` has `seasonNumber`, `aired`, `completed`, `monitoredDesired`,
`searchAiredUnwatchedEpisodes`, `cleanupState`, `polandAvailability`, and
`episodes`. Every `episodes[]` item has `tmdbEpisodeId`, `seasonNumber`,
`episodeNumber`, optional advisory `tvdbId`, `title`, `firstAired`, `aired`,
`watched`, `lastWatchedAt`, `plexRatingKey`,
`watchedByConfiguredPlexAccount`, and `plexLastViewedAt`. Schema-v3 exports
contain regular seasons only; season zero and specials cannot select or
authorize a destination.

TVDB is mandatory for a Sonarr action. Missing, nonpositive, or conflicting
TVDB identity is a per-show blocker and title/year fallback is prohibited.
`sonarrDesired` and `sonarrMonitoredDesired` can be true only for a
`verified` identity with a positive TVDB ID. Every other identity state is
blocked, including retained conflict evidence and any malformed export input.
Selected-season `unknown` or `stale` evidence blocks new Sonarr work. Plex
library media is never altered, and neither manual nor worker origin permits a
Sonarr file, season, or series removal.

Retained schema-v2 generations remain persistence-readable only for rollback
and the one-time migration workflow. They cannot be returned by this endpoint
or drive a new destination mutation. A `404` is not an empty snapshot and no
worker may infer cleanup from it.

# Links

- [VOD Filter Worker](../systems/vod_filter_worker.md)
- [Production Movie Sync](../architecture/movie_sync_production.md)
- [TV Sync Read Model](../architecture/tv_sync_read_model.md)
