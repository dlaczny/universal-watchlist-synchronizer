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
only writes are the ones described below.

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
| A movie finished in Plex in the last three days | `POST /sync/history`, checked every ten minutes. |
| A new entry in the Letterboxd diary feed | `POST /sync/history`, checked after the start and every hour. |
| A new or changed rating in the Letterboxd diary feed | `POST /sync/ratings`, checked every hour. |
| A movie added to or removed from the Letterboxd watchlist | `POST /sync/watchlist` or `/sync/watchlist/remove`, checked every hour. |

The app shows a change at once; the next sync confirms it.
`Trakt__SavePlexHistory=false` (`TRAKT_SAVE_PLEX_HISTORY` in the home stack)
turns the Plex part off.

## Movies

`MovieHistoryService` is the only place that saves movies, so that two sources never
save the same evening twice. It reads `GET /sync/watched/movies` first and skips a play
less than two days from the last known play of the movie. When the history cannot be
read, nothing is saved.

The Letterboxd diary covers movies seen in a cinema. It needs `Letterboxd:DiaryUrl`.
`Trakt__SaveLetterboxdDiary=false` (`TRAKT_SAVE_LETTERBOXD_DIARY`) turns it off.

- An entry that is not a rewatch is skipped when Trakt has any play of the movie.
- The time is that of the entry when it was added on the same day, otherwise 20:00.
- Handled entries are stored in the `diary_history` settings document. A play that the
  user removes from Trakt does not come back. A movie unknown to Trakt is tried again.
- `movies/import` is for an old history, for example an export from Letterboxd. It
  compares every play with the whole history, so it can be started again, but only after
  five minutes: Trakt shows new plays in the history with a delay. Without
  `watchedAt` the movie is saved as watched on an unknown day.
- [Watched cleanup](../architecture/watched_cleanup.md) reads the diary and Plex for
  movies, not Trakt, so these plays do not change what it deletes.

## Copy of Letterboxd

With `Trakt__MirrorLetterboxd=true` (`TRAKT_MIRROR_LETTERBOXD`), `MovieMirrorService`
copies movie ratings and the movie watchlist to Trakt every hour. Letterboxd is the
original: nothing is ever written to it. The state is in the `movie_mirror` settings
document.

- Half a star is one point, so 3.5 stars are 7. A rating is sent when it is new or changed.
- A movie is removed from the Trakt watchlist only when this copy added it, or saw it on
  both lists, and it left Letterboxd. Trakt drops watched movies by itself, and they are
  not added again.
- An empty Letterboxd watchlist, or more than 20 removals at once, changes nothing.
- When the account limit from `GET /users/settings` has no room for all movies and 25 more
  items, no movie is added, so that new series always fit.
- The feed has only the latest dated entries. An export of Letterboxd (`letterboxd/export`)
  adds movies that were only marked as watched, and older ratings.
- Movies that are watched, rated or listed in Trakt but not in Letterboxd come in one
  [phone message](phone_notifications.md), once per movie, after three days. A movie that
  was only marked as watched in Letterboxd, without a date, looks missing until the next
  export. Personal lists do not count.
- Movies on the Trakt watchlist are not downloaded. Radarr reads Letterboxd.

## Old Series

`shows/import` saves an old series history, for example from MyAnimeList. It answers with
the result of every series, and saves only with `preview=false`.

- A part of a series has `season`, `from`, `to`, and `watchedAt`. Without `season` the
  numbers count through all regular seasons. Without `to` the season was watched to its end.
- A series with aired episodes left unwatched, or with `abandoned=true`, is dropped on Trakt
  (`POST /users/hidden/dropped`) before and after its episodes are saved. So an import never
  adds a series to continue, and no season is requested for it.
- Episodes that Trakt already has are skipped. A series without new episodes stays as it is.
- `watchedAt` is required, because the TV source rejects episodes without a time. Use the real
  time: [Watched cleanup](../architecture/watched_cleanup.md) reads it.
- Repeat an import only after five minutes, as with movies.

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
| `GET /api/integrations/trakt/letterboxd` | Limits of the account, what the copy of Letterboxd would change, and movies that only Trakt has. Changes nothing. |
| `GET /api/integrations/trakt/export` | The whole account for a backup, see [Export](#export). `503` when it cannot be read completely. |
| `POST /api/integrations/trakt/letterboxd/export` | Takes `{watched: [tmdbId], ratings: [{tmdbId, rating, ratedAt}]}`. Counts only, unless `preview=false`. |
| `POST /api/integrations/trakt/lists/{name}/items` | Adds `{shows: [{tmdbId, season}], movies: [tmdbId]}` to the personal list with this name. The backend never reads personal lists, so nothing on them is downloaded. |
| `POST /api/integrations/trakt/shows/import` | Saves a list of `{tmdbId, watched, abandoned}`. Counts only, unless `preview=false`. |
| `POST /api/integrations/trakt/movies/import` | Saves a list of `{tmdbId, watchedAt}`. Counts only, unless `preview=false`. |

# Export

`GET /api/integrations/trakt/export` returns the raw items of Trakt with their Trakt,
TMDB, TVDB, and IMDb IDs: `{version, exportedAt, counts, data, lists}`. It changes nothing.

- `data` has every play of movies and episodes, ratings of movies, series, seasons, and
  episodes, the watchlist, and dropped series. `lists` has the personal lists with their items.
- All pages are read. When a page repeats an item, or the account changes during three
  reads in a row, the answer is `503`, never partial data.
- Comments, favorites, notes, and lists of other people are not included.
- The home server saves it every day, next to a dump of the database.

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
