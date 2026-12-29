---
type: API
title: Backend API
description: HTTP contracts for health, browsing, source synchronization, images, status, and worker exports.
tags:
  - api
  - backend
  - worker
timestamp: 2026-08-14T00:00:00Z
version: 0.7.1
---

# Boundary

The backend serves cached MongoDB data to clients and complete desired movie
state to the production worker. On the trusted LAN, browse/detail routes,
read-only exports, and `GET /api/sync/status` require no API key. Every
`POST /api/sync/*` route requires `X-Watchlist-Sync-Key` when `Sync:ApiKey` is
configured; Production startup fails when that key is missing. The three exact
retired Trakt routes return the same `410 Gone` response with or without a
sync key and perform no OAuth, upstream, or persistence operation.

# Health And Browse

| Endpoint | Contract |
|---|---|
| `GET /healthz` | Lightweight process health; does not prove integration or MongoDB health. |
| `GET /api/watchlist` | Cached browse rows filtered by `collection`, `availability`, `sort`, and TV-only `state`. |
| `GET /api/watchlist/{id}` | Cached detail row or `404`. |
| `GET /api/sync/status` | Latest persisted backend sync status or `404`; MongoDB outage returns `503`. |

`GET /api/watchlist` accepts:

| Query | Values | Default |
|---|---|---|
| `collection` | `all`, `movie`, `tv` | `all` |
| `availability` | comma-separated `plex`, `not_on_plex`, `unreleased`, `unknown_match` | all |
| `sort` | `added_desc`, `title_asc` | `added_desc` |
| `state` | TV-only `active`, `caught_up`, `retired` | `active` when `collection=tv`; active TV only when `collection=all` |

Invalid query values return `400`. Selecting Plex availability may include
Plex-only movies with `source=plex` and `libraryMembership=plex_only`.
`state` with `collection=all` or `collection=movie` returns `400`. TV browse
and detail rows keep the existing common movie fields and add a nullable `tv`
object. `GET /api/watchlist/{id}` returns `404` when no cached item exists.
These objects expose no credential, authorization, mutation, or apply field.

The public TV contract is source-neutral schema v3. Common TV rows use
`id=tv-tmdb-{tmdbId}`, `source=scrob`, and the positive TMDB ID as `sourceId`.
Detail routing accepts only the canonical decimal form
`tv-tmdb-{positive-int32}`. Empty, zero, negative, overflowing, leading-zero,
or otherwise noncanonical reserved TV IDs return the normal missing-item `404`
without loading the published TV generation.
The exact v3 TV field names are:

```text
GET /api/watchlist?collection=tv
  items[].tv: {
    contractVersion, tmdbId, lifecycleState, lastLifecycleEvent,
    sourceStatus, sourceMembership, identityStatus, airedEpisodes,
    completedEpisodes, nextEpisode, seasonCleanupPending, plexAvailability,
    availability, anyRegularSeasonAvailability, relevantSeasonNumber,
    relevantSeasonAvailability
  }

GET /api/watchlist/{id}
  item.tv: {
    contractVersion, tmdbId, lifecycleState, lastLifecycleEvent,
    sourceStatus, sourceMembership, identityStatus, airedEpisodes,
    completedEpisodes, lastWatchedEpisode, nextEpisode, availability,
    anyRegularSeasonAvailability, destinations, seasons
  }
  sourceMembership: { scrobWatchlist, scrobNextUp }
  seasons[]: { seasonNumber, airedEpisodes, completedEpisodes,
    hasKnownFutureEpisode, cleanupState, availability, episodes }
  episodes[]: { tmdbEpisodeId, seasonNumber, episodeNumber, title, airedAt,
    watched, watchedAt }
```

`contractVersion` is `3`. `anyRegularSeasonAvailability` is `available` when
any regular season is available, `confirmed_unavailable` when every usable
regular season is confirmed unavailable, and `uncertain` otherwise. Normal
browse/detail reads require the current published generation to be schema v3;
a retained schema-v2 current pointer returns HTTP `503` with
`code=tv_schema_v3_generation_required` and is never translated.

Details of a movie in the Plex library carry `plexUrl`, which opens its page in
the Plex app for Android. It is left out until a Plex sync reads the server ID.

Movie detail rows also carry `streamingLinks`, an array that is empty when no
link is known:

```text
streamingLinks[]: { providerId, providerName, webUrl, androidUrl, androidTvUrl }
```

`androidUrl` and `androidTvUrl` are nullable. `androidTvUrl` may be an Android
`intent://` URI. See [JustWatch](../integrations/justwatch.md).

Browse and detail rows of movies carry `tmdbId`, `genres`, `runtimeMinutes`,
`originalLanguage`, `watched`, and `ratings: { imdb, rottenTomatoes, metacritic,
letterboxd }`. Each rating is nullable. See [MDBList](../integrations/mdblist.md).
Rows whose [TMDB](../integrations/tmdb.md) themes are known also carry `moods`, an array of
shelf keys, and a nullable `saga: { id, name, releaseDate }`.

Titles in Plex carry the time when Plex got them: movies as `libraryAddedAt`, series as
`tv.libraryAdded: { addedAt, seasonNumber, episodeNumber, episodeCount }` for the newest
episode. `episodeCount` counts episodes of that season added within a day.

# Search, Services, And Requests

| Endpoint | Contract |
|---|---|
| `GET /api/search?query=&scope=` | Movies by title. `scope=streaming` (default) searches the chosen services, `scope=everywhere` any movie. |
| `GET /api/popular` | `{ movies, series, worldMovies, worldSeries }`: this week's [popular titles](../integrations/justwatch.md) on any service, as search rows with `offers` (`subscription`, `free`, `rentOrBuy`: service names). `503` when the ranking is not known. |
| `GET /api/settings/streaming-services` | Known services: `[{ providerId, name, selected }]`. |
| `PUT /api/settings/streaming-services` | Saves `{ providerIds: [] }`, asks Radarr to read its lists, and returns the services. |
| `POST /api/requests/movies` | Adds `{ tmdbId }` to [Radarr](../integrations/radarr.md) and starts a search. |
| `GET /api/requests/movies/{tmdbId}` | Reads how far a request is: `status` (`none`, `searching`, `waiting`, `downloading`, `importing`, `downloaded`, `not_configured`, `unavailable`), `progress` in percent, `minutesLeft`, `stalled`. |

Search accepts 2 to 100 characters, otherwise `400`, and returns `503` when its
source does not answer. A movie already on the watchlist or in Plex comes back as
that row. Other movies have `libraryMembership=not_on_watchlist` and an ID that
`GET /api/watchlist/{id}` does not know, so search rows carry `streamingLinks`.

A request returns `status=added|search_started|already_downloaded`, `503` with
`not_configured` without a Radarr key, or `502` with `unavailable`. These routes
have no sign-in, so the API must stay inside the home network.

# Watched Cleanup

[Watched Cleanup](../architecture/watched_cleanup.md) explains the rules.

- `GET /api/cleanup` returns `enabled`, `kept` (keys such as `movie:603` and
  `series:1396`), `scheduled` (`key`, `keepKey`, `title`, `bytes`, `removeAt`, and
  `item` as in browse results, or null), and `removed`.
- `GET /api/cleanup/preview` lists started and watched titles with what the rules say
  about each now. With `sources=true` it also searches the
  indexers, which takes minutes. It changes nothing. When a source cannot be read it
  returns `502`.
- `PUT /api/cleanup/kept` with `mediaType` (`movie` or `tv`), `tmdbId`, and `kept`
  protects a movie or a whole series, or takes that back.
- `POST /api/cleanup/requests` with `mediaType`, `tmdbId`, and for series optional
  `seasonNumber` and `episodeNumber` puts files on the shelf. It returns `files` and
  `status`: `scheduled`, `no_files`, `unavailable`, or `disabled`.

# Streaming Plays

[Streaming Plays](../architecture/vod_plays.md) explains the recognition. Nothing is
saved to Trakt.

- `POST /api/vod/plays` takes what a streaming app said: `id` (GUID), `app` (Android
  package), `title`, `displayTitle`, `displaySubtitle`, `mediaId`, `date`,
  `durationSeconds`, `positionSeconds`, `playedSeconds`, and `watchedAt`. The same `id`
  is stored once. `503` means that the device should try again later.
- `GET /api/vod/plays` returns the last 100 plays, the newest first, with `status`
  (`certain`, `uncertain`, `unknown`, `unfinished`) and `matches`.

# Started Titles

`GET /api/plex/started` returns up to ten movies and episodes that were stopped in the
middle in Plex, the one played last first: `mediaType`, `tmdbId` (of the series for an
episode), `seasonNumber`, `episodeNumber`, `episodeTitle`, `lastPlayedAt`, `positionMs`,
and `durationMs`. A title stopped after 80% counts as finished. Only the last played
episode of a series counts, and titles not played for 16 weeks are left out. `503` means
that Plex cannot be read now.

# Movie Sync

`POST /api/sync/movies` is the production source-refresh operation. It runs:

1. Letterboxd movie import.
2. TMDB movie enrichment.
3. Plex movie inventory and availability sync.

It does not run TV sync. The response includes `startedAt`, `finishedAt`, each
stage result, and overall `status=completed|partial`. The nested Letterboxd
result includes `itemsFetched`, `itemsUpserted`, `itemsMarkedWatched`, and the
published `sourceSnapshotId`. TMDB not-found or failed items make the result
partial.

An empty Letterboxd result is not a successful empty watchlist. Empty,
duplicate, malformed, or nonpositive source identities are rejected before any
repository read or write. The API returns a dependency error and publishes no
lifecycle transition or source snapshot.

# Other Sync Operations

| Endpoint | Purpose |
|---|---|
| `POST /api/sync/letterboxd` | Import Letterboxd movies. |
| `POST /api/sync/tmdb/movies` | Enrich all imported movies. |
| `POST /api/sync/tmdb/movies/{id}` | Enrich one movie or return `404`. |
| `POST /api/sync/plex/movies` | Refresh Plex movie inventory and matching. |
| `POST /api/sync/availability/refresh` | Run stale-aware Plex availability refresh. |
| `POST /api/sync/tmdb/tv` | Returns `410 Gone` with `code=legacy_tv_sync_disabled`; the TMDB-account TV route is retired. |
| `POST /api/sync/tv` | Runs one protected scheduled full TV generation. The source-neutral response includes `scrobWatchlistItemsFetched`, `completedHistoryItemsFetched`, `nextUpItemsFetched`, provider failure count, generation ID/kind, and `mutationCapable=false`. |
| `POST /api/sync/all` | Runs the established movie sequence and then one scheduled full TV generation when TV is wired; typed TV failures produce an HTTP `200` partial combined result. |

TV source/validation/race failures publish no candidate and preserve the
previous TV generation. Typed Scrob and TMDB dependency failures use stable,
redacted error responses. The endpoint never converts a failed provider
observation into unavailable.

The successful manual TV sync result has this exact JSON shape:

```text
{
  status, startedAt, finishedAt, generationId, kind,
  scrobWatchlistItemsFetched, completedHistoryItemsFetched,
  nextUpItemsFetched, showsPublished,
  providerFailures, mutationCapable, healthReasons
}
```

`generationId` identifies the newly published immutable generation and `kind`
is the generation kind (for this endpoint, `scheduled_full`).
`mutationCapable` remains `false`; it is a compatibility field and never
authorizes a destination, history, or cleanup operation. A failed request has
no new `generationId` and preserves the previous published generation.

# TV Generation Retention Failures

Before collecting any Scrob or TMDB source, staging a candidate, or changing
the published pointer, `POST /api/sync/tv` requires a successful retention
pass. A mandatory retention failure returns HTTP `503`
with this safe JSON body:

```json
{
  "code": "tv_generation_retention_failed",
  "error": "TV generation retention is temporarily unavailable."
}
```

The failure body has no generation ID or underlying exception detail, no
candidate-generation write has occurred, and the previous published generation
remains readable. After durable publication, retention is best effort. A
deferred cleanup logs redacted operational metadata: the stable code
`tv_generation_retention_deferred`, retention mode, and exception type. It
does not log inner exception detail or change the successful response, even
when cancellation caused the cleanup failure. The mandatory pass retries
cleanup before the next staging operation.

For `POST /api/sync/all`, a typed retention failure does not discard already
completed Letterboxd, TMDB movie, or Plex movie stage results. The endpoint
returns the established HTTP `200` combined response with overall
`status=partial`; its TV result has `status=failed`, an empty `generationId`,
`mutationCapable=false`, and the single health reason
`tv_generation_retention_failed`. This TV result is non-mutation-capable and
contains no secret or inner exception detail.

# Retired Trakt Routes

The former management surface is permanently non-operational. Each exact
route returns HTTP `410 Gone` with this stable body, regardless of sync-key
presence:

```json
{
  "code": "trakt_integration_retired",
  "error": "The Trakt integration is retired."
}
```

| Endpoint | Contract |
|---|---|
| `POST /api/integrations/trakt/device/start` | Returns the fixed retirement response. |
| `GET /api/integrations/trakt/status` | Returns the fixed retirement response. |
| `DELETE /api/integrations/trakt/connection` | Returns the fixed retirement response. |

These are exact route mappings, not a catch-all under `/api/integrations`.
They never redirect, issue a token, contact Trakt, or read/write MongoDB.
This applies while `Trakt:Enabled` is false. When it is true, the same routes
connect the account, as described in [Trakt](../integrations/trakt_source.md).

# Image Proxies

| Endpoint | Contract |
|---|---|
| `GET /api/images/tmdb/{size}/{fileName}` | Proxies `w500` or `w1280` TMDB artwork and caches it in memory. |
| `GET /api/images/plex/{ratingKey}/{kind}` | Proxies `poster` or `backdrop` for a stored Plex movie. |

Image errors use `400` for invalid shape, `404` for missing content, `502` for
upstream failure, and `503` when required Plex proxy configuration is missing.

# Exports

Worker contracts are documented separately in [Export Endpoints](export_endpoints.md).
Browse, detail, compatibility export, TMDB enrichment, and Plex matching expose
only active Letterboxd IDs from the latest published manifest. Watched rows are
retained for audit and cleanup authorization but are absent from normal reads.

`GET /api/export/tv/sync-state` is read-only and returns `404` until one TV
generation has been published. It requires a valid current schema-v3
generation and returns HTTP `503` with `code=tv_schema_v3_generation_required`
for a retained schema-v2 current pointer or invalid v3 publication. The exact
top-level source counts are `scrobWatchlistCount`, `completedHistoryCount`, and
`nextUpCount`. `destinationSync: { capable, blockers }` remains generation
capability evidence, `mutationCapable=false`, Plex history remains incapable,
and cleanup authorizations remain empty.

Each v3 worker show contains `tmdbId`, supporting `tvdbId`/`imdbId`,
`sourceMembership`, `sourceStatus`, source-neutral `lifecycleState`, regular
seasons with `polandAvailability`, and aggregate
`anyRegularSeasonAvailability`. Episodes contain `tmdbEpisodeId` plus positive
`seasonNumber` and `episodeNumber`. The serialized v3 browse, detail, status,
sync-result, and export objects contain no legacy Trakt show/episode identity,
status, or membership field.
`destinationSync.capable` means only that the immutable generation is valid,
published, and has no manifest validation failures. It is not an apply command,
and the worker still requires complete live collection, exact identity, current
provider evidence, host gates, and an explicit `--apply` before a reversible
destination action.

TVDB is the identity required for Sonarr actions. Missing, nonpositive, or
conflicting TVDB values fail closed; title/year matching cannot authorize an
action. The worker chooses one regular season (Season 1 when unstarted,
otherwise the next-episode season or next aired season after completion) and
uses that season's PL provider observation. A selected season that is
`unknown` or `stale` blocks a new Sonarr action. `GET /api/export/sonarr/tv`
remains a compatibility empty array with
`X-Watchlist-Contract: compatibility-only`; neither route performs a Sonarr
operation.

`GET /api/sync/status` remains a public read and returns `404` when there is no
persisted backend sync status. Its optional TV object uses exact names:

```text
{
  status, lastSuccessfulSyncAt,
  tv: {
    sourceStatus, lastSourcePoll, lastCompleteGeneration, generationAge,
    scrobWatchlistCount, completedHistoryCount, nextUpCount,
    activeCount, caughtUpCount, sourceRemovedCount, providerErrorCount,
    mutationCapable, healthReasons
  }
}
```

`sourceStatus` is `ready` when a valid current schema-v3 generation is readable
and `lastSourcePoll` is that generation's completed coherent collection time.
`providerErrorCount` counts only canonical show/season provider-stage failures;
identity failures and malformed enrichment diagnostics do not contribute.
The retired `GET /api/integrations/trakt/status` always returns `410` and must
not be used as a substitute for this public operational status.

# Links

- [Backend Service](../systems/backend_service.md)
- [Watchlist Item](../data_models/watchlist_item.md)
- [Availability States](../data_models/availability_states.md)
- [TV Show](../data_models/tv_show.md)
