---
type: System
title: Backend Service
description: .NET service that owns movie sync plus Scrob-sourced TV generations, metadata, MongoDB persistence, HTTP contracts, and exports.
tags:
  - backend
  - dotnet
  - mongodb
  - api
timestamp: 2026-07-31T00:00:00Z
version: 0.5.0
---

# Structure

The backend under `backend/` targets .NET 10.

| Project | Responsibility |
|---|---|
| `Watchlist.Domain` | Core media, source, availability, and watchlist records. |
| `Watchlist.Application` | Queries, DTOs, sync orchestration, matching, and ports. |
| `Watchlist.Infrastructure` | MongoDB repositories, external clients, retries, and options. |
| `Watchlist.Api` | Minimal API routes, auth filter, image proxies, errors, and dependency wiring. |

# Movie Services

| Service | Role |
|---|---|
| `LetterboxdMovieSyncService` | Validates a non-empty source, computes lifecycle transitions, and publishes a source snapshot. |
| `TmdbMovieEnrichmentService` | Resolves movie identity, metadata, and provider availability. |
| `PlexMovieSyncService` | Stores Plex movie inventory and updates availability matches. |
| `MovieSyncService` | Runs the three movie stages in order and returns completed or partial status. |
| `WatchlistExportService` | Produces one coherent active/watched worker snapshot and compatibility exports. |
| `PlexMovieMatcher` | Matches IMDb, then TMDB, then unique normalized title/year. |

`CombinedSyncService` runs the established movie stages and then one scheduled
full TV generation when TV is wired. The former TMDB TV watchlist route is
retired (`410 Gone`). `TvSyncService` owns complete Scrob TV generations and
`TvSyncHostedService` polls the source fingerprint every five minutes, with
scheduled full generations due every six hours; neither adds a destination
mutation path.

# Scrob Source And Scheduling

The backend authenticates to Scrob with `X-Api-Key`, collects the configured
private list, complete paginated episode history, and uncapped Next Up state,
and verifies matching before/after fingerprints. It has no Scrob destination
credentials or write path. The former Trakt routes are exact `410 Gone`
tombstones and no Trakt client, OAuth service, token protector, or hosted
poller is registered.

`TvSyncService` holds one process-wide TV coordinator lease from the current
published-generation read through both retention passes and publication. After
the current generation is loaded and validated, required retention runs before
Scrob/TMDB source collection or staging. It then reads the complete Scrob
source union, prior retained rows, schedules, and exact-ID TMDB enrichment. It
stages every candidate and advances the Mongo pointer only after validation.
Source, pagination, schedule, identity, or fingerprint-race failure leaves the
old published generation intact. TMDB
provider failure produces `unknown` or `stale`, not unavailable.

The hosted scheduler applies one bounded startup jitter, then awaits each full
cycle before waiting another five minutes. A changed fingerprint requests an
`activity_full`; an unchanged poll publishes nothing. A `scheduled_full` takes
precedence every six hours and refreshes TMDB even when the source is unchanged.

After durable publication, retention runs again as best effort. A failure or
cancellation in that pass is logged as `tv_generation_retention_deferred`,
does not change the successful sync response, and is retried by the required
pass before the next staging operation. Required failures use
`tv_generation_retention_failed`; API and hosted-service mappings keep that
stable code, and retention logs include only stable codes, counts, modes, and
exception types rather than inner messages or credentials.

# Persistence

- `watchlist_items`: normalized movie records plus legacy-TV migration input;
  published TV reads do not use legacy rows.
- `plex_library_items`: latest Plex movie inventory.
- `sync_runs`: source and integration status used for freshness.
- `letterboxd_source_snapshots`: immutable active and watched lifecycle
  manifests; written last and read once per worker export.
- `trakt_connections`: protected historical device/OAuth state retained only
  for the migration and rollback window; the v3 runtime does not access or drop it.
- `tv_shows`, `tv_sync_manifests`, `tv_lifecycle_events`: immutable Phase 1 TV
  generations, publish pointer, and lifecycle history. Retention affects only
  noncurrent generation documents in these three collections: generation show
  rows, lifecycle-event children, and generation manifests.

TV generation retention is bounded independently of movie persistence. It does
not delete from `watchlist_items`, `letterboxd_source_snapshots`, `sync_runs`,
index definitions, protected connection state, or any other collection.
Within `tv_shows`, legacy rows are preserved. Malformed or uncertain physical
generation identities are preserved, and a malformed manifest or published
pointer fails closed. The current published generation is always protected.
For expired generations, acknowledged deletes run show rows first, lifecycle
events second, and manifests last.

`watchlist_items` retains watched Letterboxd movie documents and their event
history. Active-only repository filters use the latest manifest for browse,
TMDB enrichment, Plex matching, and compatibility export. If no manifest exists
during migration, existing Letterboxd documents are treated as the active
baseline. Before its first document update, the lifecycle writer publishes a
bootstrap manifest for that baseline with no watched authorizations. A failed
first write therefore cannot expose partially updated documents as current
source authority.

MongoDB failures are not replaced with process-local fallback data. Seed data
is inserted only when configured collections are empty.

# Configuration

| Section | Required production content |
|---|---|
| `Sync:ApiKey` | Shared key for every sync mutation. Required at Production startup. |
| `MongoDb` | Connection string, database, and collection names including `LetterboxdSourceSnapshotsCollectionName`. |
| `Letterboxd` | Watchlist proxy URL. |
| `Tmdb` | Access token, base/image URLs, PL provider region, stable owned provider IDs, and metadata/provider cache intervals. |
| `Plex` | Base URL and token. |
| `Scrob` | Reachable base URL, API key, positive dedicated-list ID, finite HTTP/bound limits, exact five-minute source poll, six-hour full-sync interval, and bounded startup jitter. |
| `TvGenerationRetention` | Seven-day inclusive maximum age, 48 total retained generations including current, and a 24-hour orphan grace period. |

ASP.NET environment overrides use double underscores, for example
`Sync__ApiKey` and `MongoDb__ConnectionString`. Local secrets belong in the
ignored `appsettings.Development.Local.json`; host secrets belong in
`/opt/watchlist-prod/config/backend.env`.

The v3 runtime has no ASP.NET Data Protection consumer. Existing host key data
is preserved outside the current container contract only for prior-release
rollback and is never deleted automatically.

# Container Contract

`backend/src/Watchlist.Api/Dockerfile` publishes a non-root `app` image with a
`curl` healthcheck against `/healthz`. The root filesystem is read-only in
production Compose, with only a bounded `/tmp` tmpfs.

# Links

- [Backend API](../apis/backend_api.md)
- [Export Endpoints](../apis/export_endpoints.md)
- [MongoDB](../integrations/mongodb.md)
- [Validation](../runbooks/validation.md)
- [TV Sync Operations](../runbooks/tv_sync_operations.md)
