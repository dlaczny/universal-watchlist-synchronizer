---
type: Integration
title: Trakt TV Source
description: Optional TV source that reads one Trakt account's watchlist, watched episodes, and next episodes.
tags:
  - trakt
  - tv
  - oauth
timestamp: 2026-12-28T00:00:00Z
version: 1.0.0
---

# Role

`Trakt:Enabled=true` makes one connected Trakt account the TV source instead of
Scrob. It is off by default. Reads never change the account. The
only writes are the watched episodes described below; lists and ratings stay
untouched.

`TraktTvSource` fills the same source contract as the Scrob collector, so TMDB
enrichment, generations, exports, and clients do not change. Contract fields
keep their `scrob` names, for example `scrobWatchlistCount`. To move to another
service, implement `IScrobTvSourceCollector` and `ITvSourceFingerprintReader`.

# What Is Read

| Trakt request | Used as |
|---|---|
| `GET /sync/last_activities` | Change check every five minutes, and race check around a full read. |
| `GET /sync/watchlist/shows/added/asc` | Watchlist membership. |
| `GET /sync/watched/shows?extended=progress` | Watched regular episodes. |
| `GET /sync/progress/up_next` | Next episode of started shows. |

The last two are read until an empty page, because their page counts are not
reliable. Shows without a TMDB ID and specials are skipped. If the account
changes during a read, nothing is published and the previous generation stays.

# What Is Written

| Cause | Trakt request |
|---|---|
| `POST /api/watched/episodes` from the app | `POST /sync/history` for the aired episodes that are not watched yet. |
| `POST /api/watched/episodes/undo` | `POST /sync/history/remove`, only for episodes that the backend saved within a day. |
| An episode watched in Plex in the last three days | `POST /sync/history`, checked every ten minutes. |

The app shows a change at once; the next sync confirms it.
`Trakt__SavePlexHistory=false` (`TRAKT_SAVE_PLEX_HISTORY` in the home stack)
turns the Plex part off.

# Set Up

1. Create an app at <https://app.trakt.tv/settings/apps/api/new>. Trakt asks for
   a linked GitHub account. Use the redirect URI `urn:ietf:wg:oauth:2.0:oob`.
2. Set the values below and restart the backend.
3. Call `POST /api/integrations/trakt/device/start` with the sync key, open the
   returned `verificationUrl`, and enter `userCode`.
4. `GET /api/integrations/trakt/status` returns `connected`. The next change
   check collects TV shows.

With the home stack, `deploy/home/connect-trakt.sh` does steps 2 to 4.

| Setting | Value |
|---|---|
| `Trakt__Enabled` | `true` |
| `Trakt__ClientId` | Client ID of the app. |
| `Trakt__ClientSecret` | Only for apps that have one. |
| `DataProtection__KeyRingPath` | Absolute path on a persistent volume. |

Trakt deletes apps that are unused for 30 days, and asks apps to show the notice
"uses Trakt but is not endorsed or certified by Trakt".

# Tokens

MongoDB keeps the connection in `trakt_connections`, encrypted with the ASP.NET
Data Protection key ring. The backend refreshes the access token itself. Losing
the key ring or the database means connecting again. Tokens and device codes are
never returned by the status route or logged.

# Routes

All routes need the sync key when one is configured. While Trakt is off, they
return `410` with `code=trakt_integration_retired` and call nothing.

| Route | Result |
|---|---|
| `POST /api/integrations/trakt/device/start` | User code and address. `409` when a sign-in is pending, `503` when Trakt or MongoDB is unavailable. |
| `GET /api/integrations/trakt/status` | Connection state without secrets. |
| `DELETE /api/integrations/trakt/connection` | Forgets the connection. |

# History

Trakt was the first TV source. Scrob replaced it on 2026-08-05. It returned as
an option on 2026-12-28 at the user's request. Schema-v2 generations from the
first version remain migration evidence only.

# Links

- [Trakt (Historical)](trakt.md)
- [TV Sync Read Model](../architecture/tv_sync_read_model.md)
- [Backend API](../apis/backend_api.md)
- [Home Preview](../runbooks/home_preview.md)
- [Scrob TV Source Replacement](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
- [Trakt API documentation](https://developer.trakt.tv)
