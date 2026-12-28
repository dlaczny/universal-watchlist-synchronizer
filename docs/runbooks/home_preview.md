---
type: Runbook
title: Home Preview
description: Run the backend and MongoDB at home for the Android app, without any automation.
tags:
  - deployment
  - portainer
  - android-tv
timestamp: 2026-12-28T00:00:00Z
version: 0.1.0
---

# Scope

`deploy/home/compose.yaml` runs MongoDB, the backend, and a small refresh loop.
It reads Letterboxd, TMDB, JustWatch, MDBList, and Plex. The movie worker is not
part of the stack. Radarr can read `/api/export/radarr/movies` as an import list,
and with a Radarr key the app can request a movie. TV shows are
off until [Trakt](../integrations/trakt_source.md) is enabled.

Keep port 5000 inside the home network. The stack has no sign-in.

# Requirements

- An x86-64 Docker host whose CPU offers AVX, which MongoDB 8 needs.
- About 1.5 GB of free memory and network access to GitHub, Docker Hub, and MCR.

# Portainer

1. Stacks, Add stack, Repository.
2. Repository URL: this repository. Reference: the branch to run. Compose path:
   `deploy/home/compose.yaml`.
3. Add the environment variables below and deploy. The first build takes a few
   minutes.

| Variable | Value |
|---|---|
| `LETTERBOXD_WATCHLIST_URL` | `letterboxd-list-radarr` address ending in `/<user>/watchlist`. |
| `TMDB_ACCESS_TOKEN` | TMDB API Read Access Token. |
| `PLEX_URL` | Plex LAN address, for example `http://192.0.2.10:32400`. |
| `PLEX_TOKEN` | Plex token. |
| `SYNC_API_KEY` | Any long random text. The refresh loop and the Trakt sign-in use it. |
| `RADARR_URL`, `RADARR_API_KEY` | Optional, for requests from the app. |
| `MDBLIST_API_KEY` | Optional, for Metacritic and Letterboxd ratings. |
| `WATCHLIST_API_PORT` | Optional, `5000` by default. |
| `TRAKT_ENABLED` | Optional. `true` turns TV shows on. |
| `TRAKT_CLIENT_ID` | Client ID of your Trakt app, needed with `TRAKT_ENABLED`. |

`bash deploy/home/add-keys.sh <radarr-url>` asks for the optional keys on the
Docker host, checks them, and keeps the other values.

`bash deploy/home/connect-trakt.sh` asks for the Trakt Client ID, turns TV shows
on, and shows the code to confirm on Trakt.

# Check

`GET /healthz` returns `ok`. The `refresh` container logs
`movie refresh finished` after the first complete run.

# Recreate Or Remove

Movies and shows are a cache: deploying the stack again rebuilds them. The Trakt
connection needs both the `mongo-data` and `keyring` volumes; without them,
connect again. Removing the stack and both volumes leaves no other data behind.

# Links

- [Android TV Client](../systems/android_tv_client.md)
- [JustWatch](../integrations/justwatch.md)
