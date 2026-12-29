---
type: System
title: Android TV Client
description: Android client for TV, phones, and tablets, optimized for remote navigation and backend-owned DTOs.
tags:
  - android
  - android-tv
  - client
timestamp: 2026-07-08T00:00:00Z
version: 0.2.0
---

# Overview

The Android client lives under `android/`. The user resumed feature work on
2026-12-28; deployment has not restarted. The client consumes backend DTOs
through `WatchlistApiClient`. It changes two things: the chosen streaming services
and movie requests.

# Runtime Contract

- Calls only the backend API.
- Does not call Letterboxd, TMDB, Plex, Radarr, or MongoDB directly.
- Does not store third-party credentials.
- Uses backend-provided image URLs.
- Loads cached watchlist data first, then triggers stale-aware availability
  refresh in the background.

# Key Classes

| Class | Responsibility |
|---|---|
| `MainActivity` | Home, Movies, Series, Search, and My VOD screens, navigation, loading, startup availability refresh. |
| `DetailsActivity` | One title, first from browse data, then refreshed from `GET /api/watchlist/{id}`, with a button for each app that can open it. |
| `WatchlistApiClient` | Builds backend paths, performs HTTP GET/POST calls, parses JSON DTOs, resolves relative image URLs. |
| `StreamingLink` | One owned service's links and the order in which to try them. |
| `ExternalAppLauncher` | Opens streaming apps, Plezy, or Plex; reduces third-party `intent://` URIs to a VIEW action, data, and package. |
| `Popular` | The ranking of popular titles; its rows are hidden when the server cannot read it. |
| `WatchlistItem` | Serializable browse item DTO used by the UI. |
| `WatchlistItemDetails` | Detail DTO and metadata summary formatting. |
| `Catalog` | Pure logic: owned services of a title, filters, sorting, search, pick for the day. |
| `TitleFacts` | Genres, runtime, language, ratings, and links of a title. |
| `Filters`, `FilterDialog` | Filter and sort logic, and its full-screen dialog. |
| `StreamingService` | One service and whether the user has it. |
| `PosterCard`, `PosterAdapter` | Poster with service badges and focus highlight; reuse of posters in the grid. |
| `Ui` | Shared colours, buttons, service names, and badges. |
| `RemoteImageLoader` | Loads images at display size, newest request first, with a memory cache. |
| `WatchlistConfig` | Build-time backend URL and grid column count. |

# UI Behavior

- Home shows poster rows: on your streaming services, recently added, popular
  movies and series on any service, ready in Plex, one row per service, mood shelves, film series in release order, not
  available yet, and Plex-only titles. Empty rows
  are hidden. A row holds 20 titles and then links to the full list in the Movies or Series tab.
- Movies and series have separate tabs. Each opens with the available titles; the
  full list and the unavailable titles are the last sources. The series tab is hidden
  while there are no series.
- Movie details follow a requested download and show its progress.
- Both tabs show a poster grid with one source at a time. Filters cover genre, decade,
  runtime, ratings, original language, and unwatched. A title without the value does
  not match.
- The series lists hold only the watchlist and the started series with a next
  episode, as in Trakt. Search still finds the others.
- A series page opens the next episode, and lists seasons and episodes. One, several,
  or all episodes up to one can be marked as watched, with undo. After five minutes
  in a streaming app, the page asks whether the opened episode was watched.
- With at most two episodes left in a season, the page asks once about downloading
  the next one, unless the series can be streamed.
- Mood shelves hold unwatched titles that can be played now. The backend decides the
  moods with trial rules in `MoodShelves`. The Movies tab has a chip for each shelf and
  series.
- Search looks through the loaded list at once and then through the chosen services.
  A button below the results searches all movies. Titles outside the library and the
  services have a `Download` button.
- My VOD chooses the services. When movies would lose their only service, a dialog
  shows how many Radarr will download before saving.
- Details show `Open in Plex` for library titles and one `Open in ...` button
  per [streaming link](../integrations/justwatch.md). `plexUrl` opens the title's
  page in Plex. When Plezy is installed the button is `Play in Plezy` instead.
- The interface is in English and Polish and follows the device language.
- The list reloads when the app returns after ten minutes.

## TV

A left rail switches screens. The top of Home describes the focused title.
Back returns from every other screen to Home.

The app also publishes two preview channels for the TV home screen, with up to 15
titles each: next to watch (started series whose next episode can be watched now) and
recently added to Plex (movies and series). They are refreshed when the app loads the
titles and every 30 minutes in the background. A title opens its details in the app.
The stock Google TV home does not show these channels. A launcher that reads them,
such as Projectivy, does, after the rows are turned on in its settings.

Movies and episodes that were stopped in the middle in Plex go to the system Watch Next
row with their progress, because the Plex app itself does not add them there now. A
title that the user takes off the row comes back only after it is played again.

## Phones And Tablets

A bottom bar switches screens, Home opens with a pick for the day, and details
scroll vertically. Streaming buttons use `androidUrl` instead of `androidTvUrl`.

# Build Configuration

| BuildConfig field | Meaning |
|---|---|
| `WATCHLIST_API_BASE_URL` | Backend URL. Emulator default is `http://10.0.2.2:5000`; TV builds use the LAN backend URL. |

# Manual Remote Test

Use only D-pad navigation, Select, and Back:

1. Confirm focus starts on the first poster and the top area describes it.
2. Confirm Down and Up move between rows and Left reaches the rail.
3. Confirm filters in Movies and Series and sorting change the grid.
4. Confirm Search finds a title and Down reaches the results and the button.
5. Confirm details open and Back returns to the same poster.
6. Confirm each `Open in ...` button opens the title in its TV app.
7. Confirm `Open in Plex` opens the title's page, not Plex Home.
8. Confirm error, empty, and missing artwork states are readable on TV.

# Links

- API: [Backend API](../apis/backend_api.md)
- Product decision: [Android TV Read-Only V1](../decisions/android_tv_read_only_v1.md)
- Validation: [Validation](../runbooks/validation.md)

