---
type: Integration
title: TMDB
description: Exact-ID movie/TV metadata, artwork, and Poland watch-provider observations.
tags:
  - tmdb
  - metadata
  - tv
timestamp: 2026-09-01T00:00:00Z
version: 0.2.0
---

# Purpose

TMDB provides movie and TV metadata, artwork, and watch-provider data. It is
not the TV membership or progress source; Scrob owns those source facts.

# Configuration

| Setting | Meaning |
|---|---|
| `Tmdb:AccessToken` / `TMDB__AccessToken` | TMDB v4 read token. |
| `Tmdb:BaseUrl` | Defaults to `https://api.themoviedb.org/3`. |
| `Tmdb:ImageBaseUrl` | Defaults to `https://image.tmdb.org/t/p`. |
| `Tmdb:ProviderRegion` | TV provider region; Phase 1 default is `PL`. |
| `Tmdb:OwnedProviderIds` | Stable subscribed provider IDs; never provider-name authority. |
| `Tmdb:Language` | Defaults to `en-US`. |

# Movie Enrichment

- Try `/movie/{id}` using Letterboxd proxy `id` as a candidate TMDB movie ID.
- Fallback through `/find/{imdbId}?external_source=imdb_id`.
- Fetch movie details for title, original title, IMDb ID, overview, release
  date, genres, runtime, poster path, backdrop path, and vote data.
- Fetch `/movie/{id}/watch/providers`.
- Store provider groups by region in MongoDB.
- Expose artwork to Android through backend-relative image proxy URLs.
- Preserve existing metadata when a temporary TMDB failure occurs.

# Movie Themes

After the movie sync the backend reads keywords, the film series, and the release
date of watchlist and Plex movies into `movie_themes`, at most once in 30 days.
They feed the mood shelves and never affect a sync decision.

# Owned Service Rules

Owned subscribed-service availability currently uses Poland flatrate providers.
Providers are matched by the stable IDs in `Tmdb:OwnedProviderIds`, never by
name: Amazon Prime Video `119`, HBO Max `1899`, SkyShowtime `1773`, and
Crunchyroll `283`.

TMDB has no per-title links to these services; see [JustWatch](justwatch.md).

Rent and buy providers do not count as owned subscribed-service availability.
`releasedOnVod` is true when Poland or the US has at least one flatrate, rent,
or buy provider.

# TV Enrichment

The backend enriches each canonical Scrob source show only through its exact
TMDB ID. It reads show
metadata and PL watch providers, then relevant numbered-season provider data.
Provider observations use `available`, `confirmed_unavailable`, `unknown`, or
`stale`. A TMDB failure retains a prior usable observation as `stale` when
possible, otherwise publishes `unknown`; it never asserts unavailable from a
failed request. `POST /api/sync/tmdb/tv` intentionally returns `410 Gone` and
does not call the former account-watchlist route.

The backend does not use Plex as TV enrichment input. The TV worker separately
collects live Plex state and requires exact compatible GUID evidence before a
destination action.

# Links

- Data model: [TV Show](../data_models/tv_show.md)
- Source contract: [TV Sync Read Model](../architecture/tv_sync_read_model.md)
- Historical source evidence: [Trakt](trakt.md)
- Integration: [Plex](plex.md)
- Backlog: [Roadmap](../backlog/roadmap.md)

