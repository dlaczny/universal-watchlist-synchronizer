---
type: Integration
title: JustWatch
description: Links that open owned streaming apps, search in their catalogs, popular titles, and IMDb and Rotten Tomatoes ratings.
tags:
  - justwatch
  - vod
  - android-tv
timestamp: 2026-12-29T00:00:00Z
version: 0.1.0
---

# Purpose

TMDB says which owned service has a movie, but gives no link to it. JustWatch
supplies web, Android, and Android TV links per title. TMDB stays the only
authority for availability and Radarr eligibility; these links never affect a
sync decision.

# Source

The backend calls JustWatch's GraphQL API, which is unofficial and may change
or stop without notice. It sends only movie titles, the region, and the media
type. A result counts only when its TMDB ID equals the movie's TMDB ID, and
only subscription offers from `Tmdb:OwnedProviderIds` are kept (JustWatch and
TMDB use the same provider IDs).

# Behavior

- Links are read during movie enrichment, only for movies on an owned service.
- Results are cached in memory for `JustWatch:CacheLifetime`.
- After a failed request, calls stop for `JustWatch:FailureBackoff` and stored
  links are kept. A failure never fails or degrades movie sync.
- Links are cleared when TMDB no longer lists an owned service.
- TV shows have no links yet.

# Search And Ratings

- `GET /api/search` asks JustWatch for movies on the chosen services.
- IMDb and Rotten Tomatoes ratings come from JustWatch when
  [MDBList](mdblist.md) has no key or no answer.

# Popular Titles

`GET /api/popular` returns JustWatch's weekly streaming charts: 10 movies and 10 series
that are popular in the region, and 15 of each that are popular in the world. Every
title has a subscription, free, rent, or buy offer in the region, so titles that are
only in cinemas are left out.

A title in both charts is shown only in the region's one. The next titles of the chart
take its place, and the places of watched movies (Plex, the Letterboxd
diary, Trakt history) and of series whose aired episodes are all watched. The charts are
kept for `JustWatch:PopularLifetime`, and after a failure the last ones stay.

# Configuration

| Setting | Default |
|---|---|
| `JustWatch:Enabled` | `true` |
| `JustWatch:GraphQlUrl` | `https://apis.justwatch.com/graphql` |
| `JustWatch:Language` | `pl` |
| `JustWatch:HttpTimeout` | `00:00:10` |
| `JustWatch:CacheLifetime` | `12:00:00` |
| `JustWatch:PopularLifetime` | `03:00:00` |
| `JustWatch:FailureBackoff` | `00:10:00` |

# Links

- [TMDB](tmdb.md)
- [Backend API](../apis/backend_api.md)
- [Android TV Client](../systems/android_tv_client.md)
