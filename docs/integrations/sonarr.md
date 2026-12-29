---
type: Integration
title: Sonarr
description: Optional per-season requests from the app, with a read-only preview.
tags:
  - sonarr
  - tv
timestamp: 2026-12-28T00:00:00Z
version: 0.1.0
---

# Purpose

The backend can show what Sonarr has for a series and request one season of it.
A request runs only when a user asks for it; nothing here is scheduled. The
separate TV worker keeps its own Sonarr client and gates.

# Endpoints

| Endpoint | Effect |
|---|---|
| `GET /api/requests/series/{tmdbId}` | Read-only preview: title, whether it is in Sonarr, quality profile, folder, and each regular season with its files. |
| `POST /api/requests/series` with `{ "tmdbId", "seasonNumber" }` | Monitors that season and searches for its missing episodes. |
| `GET /api/requests/series/{tmdbId}/seasons/{seasonNumber}` | State of a requested season, with the same fields as for a movie. |

The POST status is `added`, `search_started`, or `already_downloaded`. Errors
are `404 not_found`, `503 not_configured`, and `502 unavailable`.

# Behavior

- The series must match by TMDB ID and have a TVDB ID; titles are never matched.
- A new series is added with only the requested season monitored. Seasons that
  appear later are not monitored.
- An existing series keeps its other seasons as they are. If the whole series
  was unmonitored, only the requested season is turned on.
- A new series gets the quality profile and folder that most series in Sonarr
  use. `Sonarr:QualityProfileId` overrides the profile.
- A request may be at most one season ahead of the newest season with a watched
  episode; a series that was not started allows its first season. The preview
  names the limit as `maxSeason`, and a later season returns `too_far_ahead`.
- `estimatedEpisodeBytes` comes from the downloaded episodes in the same quality
  profile.
- Requests never remove anything from Sonarr. Only the optional
  [Watched Cleanup](../architecture/watched_cleanup.md) deletes files.

# Automatic Seasons

With `Sonarr:AutomaticSeasons=true` the backend checks every five minutes for series
that were added to the Trakt watchlist. The first run only remembers the current
watchlist, so series that are already there never start by themselves.

- An added series gets the season of its next episode. When at most two aired
  episodes of that season are left, it also gets the next season.
- The limit of one season ahead stays. Each season is requested once. A series that
  leaves both Trakt lists is left alone, and adding it again does not restart it.
- A season that a chosen streaming service has, even in part, is not requested, nor
  is one whose missing episodes are all in Plex.
- Without data for a season, the availability of the series counts. Without that too,
  the season is taken as not streamable.
- Everything due is requested at once. It waits while Plex or Sonarr cannot be read, or
  when less than 200 GB would stay free after the queue and the new seasons (50 GB each).

`GET /api/requests/series/automation` shows the followed series and what is due, and
changes nothing.

# Configuration

| Setting | Default |
|---|---|
| `Sonarr:BaseUrl` | empty (requests are off) |
| `Sonarr:ApiKey` | empty (requests are off) |
| `Sonarr:AutomaticSeasons` | `false`; the home stack turns it on, and `SONARR_AUTOMATIC_SEASONS=false` turns it off |
| `Sonarr:QualityProfileId` | the most common profile |

# Links

- [Radarr](radarr.md)
- [Backend API](../apis/backend_api.md)
- [TV Sync Read Model](../architecture/tv_sync_read_model.md)
