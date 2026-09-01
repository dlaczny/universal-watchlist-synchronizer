---
type: Runbook
title: Local Development
description: Local backend, production movie-worker, and on-hold Android commands.
tags:
  - local-development
  - backend
  - worker
timestamp: 2026-09-01T00:00:00Z
version: 0.3.0
---

# Backend

```powershell
docker compose up -d mongo
dotnet run --project backend\src\Watchlist.Api\Watchlist.Api.csproj --urls http://localhost:5000
Invoke-RestMethod http://localhost:5000/healthz
```

Use the ignored
`backend/src/Watchlist.Api/appsettings.Development.Local.json` for local
credentials. Set `Sync:ApiKey` there when testing authenticated mutation.

The active TV runtime binds `Scrob` with `ValidateOnStart`. Before starting the
backend, set `Scrob:BaseUrl`, `Scrob:ApiKey`, and a positive immutable
`Scrob:ListId` in the ignored local file. For plain HTTP, also set
`Scrob:AllowPrivateLanHttp=true`. The generic local option validator permits a
literal loopback or private-LAN address; this does not weaken the production
deployer, which rejects loopback because the API runs in a separate container.
Keep the checked-in five-minute source poll, six-hour full-sync interval, and
bounded limits unless a test explicitly overrides them.

```powershell
$env:TRAKT_HISTORY_SYNC_APPLY="false"
$env:TV_SYNC_APPLY="false"
```

Local TV sync reads Scrob and TMDB and publishes one immutable schema-v3
generation. It does not require Trakt OAuth or a data-protection key ring. The
three retired Trakt routes return `410 Gone` with
`code=trakt_integration_retired`; they are compatibility tombstones, not a
local authorization workflow.

# Movie Worker

Run from `workers/vod-filter` after creating an ignored `.env`:

```powershell
$env:WATCHLIST_SOURCE="watchlist_app"
$env:WATCHLIST_APP_URL="http://localhost:5000"
$env:WATCHLIST_APP_SYNC_KEY="local-only-matching-backend-key"
$env:MOVIE_SYNC_APPLY="false"
python sync_movies.py --skip-backend-sync
```

Review `data/reports/` before using `python sync_movies.py --apply`. The legacy
direct-source commands are compatibility tools, not the production path.

# Android TV

Android TV work is deferred and must not be started or resumed without an
explicit user request. Its commands remain in the
[Android TV Integration Backlog](../backlog/android_tv_tv_integration.md).

# Links

- [Validation](validation.md)
- [VOD Filter Operations](vod_filter_operations.md)
- [TV Sync Operations](tv_sync_operations.md)
