---
type: Architecture
title: Streaming Plays
description: How the Android app notices titles watched in streaming apps, and how the backend recognizes them.
tags:
  - android-tv
  - justwatch
  - trakt
timestamp: 2026-12-29T00:00:00Z
version: 0.1.0
---

# Purpose

The Android app notices what was watched in HBO Max, Prime Video, SkyShowtime, Disney+,
and Crunchyroll, also when the title was not opened from the watchlist.

This is a trial. Titles are only listed on the "Watched on streaming" screen. Nothing is
saved to Trakt, so nothing here can lead to a [deleted file](watched_cleanup.md).

# On The Device

`VodListener` reads the media sessions of these five apps. Android allows that only to an
app with notification access, so the user must turn the access on. The manifest turns
every notification type off for the service, and the code reads no notification.

A title is reported once, after 90% of it. At least one minute must have played, so a
jump to the end does not count. When the app does not say the length, the title is
reported when its playback ends after the tenth minute. Reports wait on the device until
the backend confirms them.

# What The Apps Say

Checked on a Chromecast with Android 14 on 2026-12-29:

| App | Title of the series | Episode | Length |
|---|---|---|---|
| Disney+ | `TITLE`, local | `DISPLAY_SUBTITLE`, for example `S1:O1 Pilot` | yes |
| HBO Max | `DISPLAY_SUBTITLE` | `TITLE`, English title | yes |
| Crunchyroll | `TITLE` | `DISPLAY_TITLE`, local title | yes |
| SkyShowtime | no | `TITLE`, also ones like `Odcinek 4` | yes |
| Prime Video | no | only `MEDIA_ID`, the `gti` of the web link | no |

# Recognition

`VodPlayRecognizer` compares this with [JustWatch](../integrations/justwatch.md), without
case, accents, and punctuation.

- SkyShowtime titles are searched in the followed series on that service and in its 100
  most popular ones, and among movies.
- Prime Video IDs are searched in links of the followed and the 100 most popular series,
  and then of movies.

| Status | Meaning |
|---|---|
| `certain` | One title fits, and its length too. |
| `uncertain` | Several titles fit, the length differs, or the episode title is as general as "Episode 4". |
| `unknown` | Nothing fits. |
| `unfinished` | Known from the catalog length: less than 90% was watched. |

Plays are stored in the `vod_plays` collection with everything that the app said.

# Before Saving To Trakt

Movies must go through `MovieHistoryService`, which skips a play that another source
saved within two days. Only `certain` plays may be saved without a question.

# Links

- [Backend API](../apis/backend_api.md)
- [Trakt TV Source](../integrations/trakt_source.md)
