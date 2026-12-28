---
type: Integration
title: MDBList
description: Optional source of IMDb, Rotten Tomatoes, Metacritic, and Letterboxd movie ratings.
tags:
  - mdblist
  - ratings
  - movies
timestamp: 2026-12-28T00:00:00Z
version: 0.1.0
---

# Purpose

The Android client shows ratings and filters by them. MDBList is the only source
with Metacritic and Letterboxd ratings. Ratings never affect a sync decision.

# Behavior

- Ratings refresh after the movie sync, for movies whose ratings are older than
  three days, and are stored in the `movie_ratings` collection.
- Without a key, or when MDBList fails, [JustWatch](justwatch.md) supplies IMDb
  and Rotten Tomatoes only.

The API key goes in the `apikey` query parameter; the `Authorization` header
accepts only OAuth tokens.

# Configuration

| Setting | Meaning |
|---|---|
| `MdbList:ApiKey` | Free key from the MDBList preferences page. Empty turns MDBList off. |

# Links

- [Backend API](../apis/backend_api.md)
- [Home Preview](../runbooks/home_preview.md)
