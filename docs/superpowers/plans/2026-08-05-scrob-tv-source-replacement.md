---
type: Backlog
title: Scrob TV Source Replacement Implementation Plan
description: Test-first implementation and production rollout plan for replacing Trakt with a self-hosted Scrob list and Plex-scrobbled progress.
tags:
  - tv
  - scrob
  - plex
  - sonarr
  - tmdb
  - migration
  - rollout
timestamp: 2026-08-05T00:00:00Z
version: 1.0.1
---

# Scrob TV Source Replacement Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> `superpowers:subagent-driven-development` (recommended) or
> `superpowers:executing-plans` to implement this plan task-by-task. Before
> claiming any task or rollout complete, use
> `superpowers:verification-before-completion`.

**Goal:** Replace the unavailable Trakt API with a pinned, self-hosted Scrob
source while preserving automatic Plex watched progress, TMDB Poland-provider
checks, immutable Mongo generations, selected-season Sonarr behavior, and the
worker's sole-writer safety boundary.

**Architecture:** Scrob owns a dedicated `TV Watchlist` and ingests completed
Plex plays. The backend reads that list, fully paginated completed history, and
uncapped Next Up through API-key-authenticated read endpoints, then enriches a
source-neutral schema-v3 generation with TMDB schedules and provider facts.
The worker reconciles the live Plex library and Plex Watchlist from the
complete generation and remains the only Sonarr/Plex writer. Scrob is deployed
and backed up independently so API release rollback cannot remove its state.

**Tech stack:** .NET 10/C# 12, ASP.NET Minimal API, MongoDB 8, Python 3.11,
httpx, PlexAPI, SQLite, Docker Compose, Scrob 1.52.1 omnibus/PostgreSQL, TMDB
API, Sonarr API v3, xUnit, FluentAssertions, pytest, GitHub Actions.

---

## Locked Contracts

- The configured numeric Scrob list ID is the only editable desired-TV list.
- `W` is the complete dedicated Scrob list, `C` is complete Scrob Next Up,
  `L` is the live Plex TV library, and `A` means any regular season is
  available from a configured owned provider in Poland.
- Desired Plex Watchlist is exactly `L union ((W union C) intersect A)`.
- Plex-library membership bypasses provider availability because it is direct
  evidence that the title is locally playable.
- Specials never affect progress, availability, selected season, or a
  destination action.
- Sonarr still evaluates only its selected regular season. It may add, monitor,
  and search aired/unwatched episodes; it may not delete files, seasons, or
  series.
- TMDB show ID is the backend source identity. Positive TVDB show ID is
  mandatory for Sonarr and Plex mutations. Title/year fallback never
  authorizes a write.
- Scrob direct Sonarr, Radarr, Plex Watchlist push, and Plex-Watchlist-to-arr
  features stay disabled.
- A failed, incomplete, malformed, stale, ambiguous, or raced source read never
  becomes an empty desired set and never authorizes removals.
- Schema-v2 Mongo generations remain immutable and protected by the existing
  inclusive seven-day/48-generation retention policy.
- All production evidence is redacted: no credentials, Mongo URI, API key,
  private media title, or raw upstream response is printed or committed.

### Task 1: Activate the approved design and add contract assertions

**Files:**

- Modify: `docs/backlog/roadmap.md`
- Modify: `docs/reports/tv_integration_rollout.md`
- Modify: `docs/integrations/trakt.md`
- Modify: `docs/architecture/tv_sync_read_model.md`
- Modify: `docs/runbooks/tv_sync_operations.md`
- Modify: `tests/test_tv_destination_plan_docs.py`
- Test: `tests/validate_okf.py`

- [ ] **Step 1: Write failing documentation assertions**

Add assertions that the roadmap and runbook link
`2026-08-05-scrob-tv-source-replacement-design.md` and this plan, that the
runtime source is `Scrob`, and that the Trakt document is marked historical.
Assert the runbook contains the approved desired-state formula and prohibits
Scrob destination writes.

- [ ] **Step 2: Run the focused documentation test and verify RED**

```powershell
python -m pytest tests/test_tv_destination_plan_docs.py -q
```

Expected: assertions fail because the active roadmap, architecture, and
operations runbook still describe Trakt as the runtime source.

- [ ] **Step 3: Update the OKF knowledge layer**

Record:

```text
desired Plex Watchlist = L union ((W union C) intersect A)
```

Document the exact Scrob read routes, the schema-v2 compatibility window,
source-race behavior, any-season Plex rule, selected-season Sonarr rule, and
the current production rollback hold. Mark Trakt OAuth/API material historical
without deleting the migration and rollback evidence.

- [ ] **Step 4: Run GREEN and commit**

```powershell
python -m pytest tests/test_tv_destination_plan_docs.py -q
python tests/validate_okf.py
git add docs tests/test_tv_destination_plan_docs.py
git commit -m "docs: activate Scrob TV source plan"
```

Expected: both validation commands exit `0`.

### Task 2: Package a pinned, independently managed Scrob service

**Files:**

- Create: `deploy/scrob/compose.yaml`
- Create: `deploy/scrob/scrob.env.example`
- Create: `scripts/resolve-scrob-image.sh`
- Create: `scripts/deploy-scrob.sh`
- Create: `scripts/backup-scrob.sh`
- Create: `scripts/restore-scrob-backup.sh`
- Create: `tests/deployment/test_scrob_deployment.py`
- Modify: `.gitignore`
- Modify: `docs/runbooks/tv_sync_operations.md`

- [ ] **Step 1: Write failing deployment-policy tests**

Require the compose file to:

- use the exact immutable digest returned for
  `ghcr.io/ellite/scrob:1.52.1-omnibus` by the resolver, committed as an
  `@sha256:` image reference;
- bind port `7330` to the approved LAN interface, not `0.0.0.0`;
- set `ENABLE_REGISTRATIONS=false` and `TZ=Europe/Warsaw`;
- persist `/app/backend/data` and `/app/postgres/data`;
- declare a health check, restart policy, and logging limits;
- omit Sonarr/Radarr credentials and every push flag; and
- remain separate from `deploy/production/compose.yaml`.

The test must reject `latest`, a missing digest, world-readable secret files,
or a Scrob volume referenced by the API release compose.

- [ ] **Step 2: Run the deployment test and verify RED**

```powershell
python -m pytest tests/deployment/test_scrob_deployment.py -q
```

Expected: failure because the Scrob deployment package does not exist.

- [ ] **Step 3: Implement deterministic image resolution and dark deploy**

`scripts/resolve-scrob-image.sh` must resolve the multi-architecture manifest
digest for `ghcr.io/ellite/scrob:1.52.1-omnibus`, write only the immutable
image reference to stdout, and reject any tag other than `1.52.1-omnibus`.
Commit the resolved digest in `deploy/scrob/compose.yaml`.

`scripts/deploy-scrob.sh` must:

1. require `/opt/watchlist-prod/scrob/scrob.env` mode `0600`;
2. validate compose with `docker compose config --quiet`;
3. capture pre-deploy CPU, memory, free disk, and API health;
4. start Scrob without changing the API/worker compose;
5. require Scrob health and unchanged API health; and
6. leave the service dark if memory pressure, disk, or API health gates fail.

Use the omnibus image because the approved host has one CPU and two GiB RAM,
but keep PostgreSQL and app-data volumes separate so both can be backed up and
migrated.

- [ ] **Step 4: Implement backup and restore verification**

`backup-scrob.sh` must stop writes, create a consistent PostgreSQL dump plus
the app-data archive, checksum both, restart Scrob, and emit only paths,
checksums, sizes, and counts. `restore-scrob-backup.sh` must restore into
temporary isolated volumes, start a temporary loopback-only Scrob container,
pass its health check and redacted row-count checks, then remove only those
verified temporary resources.

- [ ] **Step 5: Run GREEN and commit**

```powershell
python -m pytest tests/deployment/test_scrob_deployment.py -q
bash -n scripts/resolve-scrob-image.sh scripts/deploy-scrob.sh scripts/backup-scrob.sh scripts/restore-scrob-backup.sh
git add deploy/scrob scripts tests/deployment/test_scrob_deployment.py .gitignore docs/runbooks/tv_sync_operations.md
git commit -m "ops: add pinned Scrob deployment"
```

### Task 3: Add a strict Scrob read client and complete source collector

**Files:**

- Create: `backend/src/Watchlist.Application/IScrobTvClient.cs`
- Create: `backend/src/Watchlist.Application/ScrobTvSourceSnapshot.cs`
- Create: `backend/src/Watchlist.Application/ScrobTvSourceFingerprint.cs`
- Create: `backend/src/Watchlist.Application/ScrobSourceExceptions.cs`
- Create: `backend/src/Watchlist.Infrastructure/ScrobOptions.cs`
- Create: `backend/src/Watchlist.Infrastructure/ScrobTvClient.cs`
- Modify: `backend/src/Watchlist.Infrastructure/DependencyInjection.cs`
- Create: `backend/tests/Watchlist.Application.Tests/ScrobTvClientTests.cs`
- Create: `backend/tests/Watchlist.Application.Tests/ScrobTvSourceCollectorTests.cs`

- [ ] **Step 1: Write failing client and race tests**

Cover:

- `X-Api-Key` authentication without credential logging;
- `GET /lists/{listId}` accepts only the configured user's complete series
  items with positive TMDB IDs;
- `GET /history?page=N&page_size=100&type=episode` follows every page and
  rejects page/total drift;
- `GET /history/next-up?include_hidden=true` is used and
  `/history/continue-watching` is never called;
- duplicate completed plays collapse by `(tmdbId, season, episode)` and retain
  the latest known timestamp;
- unknown timestamps remain `null`;
- season zero is ignored; and
- different before/after fingerprints throw
  `ScrobSourceRaceException`.

- [ ] **Step 2: Run focused tests and verify RED**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~Scrob"
```

Expected: compile failures because the Scrob application and infrastructure
types do not exist.

- [ ] **Step 3: Implement the read boundary**

Use this interface:

```csharp
public interface IScrobTvClient
{
    Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
        int listId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScrobWatchlistShow>> GetWatchlistAsync(
        int listId, CancellationToken cancellationToken);
    Task<ScrobHistoryPage> GetCompletedHistoryPageAsync(
        int page, int pageSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScrobNextUpShow>> GetNextUpAsync(
        CancellationToken cancellationToken);
}
```

Set a finite HTTP timeout, bound history page count and total items, validate
content type/JSON shape, and redact the header and response body from all
exceptions and logs. `ScrobOptions` must require HTTPS or an explicitly
allowed private-LAN HTTP address, positive list ID, non-empty API key, five
minute source polling, and six hour scheduled full sync.

- [ ] **Step 4: Implement coherent collection**

The collector reads a fingerprint, list, every history page, Next Up, and a
second fingerprint. It returns a snapshot only when both fingerprints match
and every set has exact unique positive identities. Next Up membership must be
cross-checked against completed regular history; an unstarted row is rejected
from `C`.

- [ ] **Step 5: Run GREEN and commit**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~Scrob"
git add backend/src backend/tests/Watchlist.Application.Tests
git commit -m "feat: collect complete Scrob TV source"
```

### Task 4: Build TMDB regular-season schedules and any-season availability

**Files:**

- Modify: `backend/src/Watchlist.Application/ITmdbTvMetadataClient.cs`
- Modify: `backend/src/Watchlist.Application/TmdbTvMetadataDto.cs`
- Create: `backend/src/Watchlist.Application/TmdbTvSeasonDto.cs`
- Create: `backend/src/Watchlist.Application/TmdbTvEpisodeDto.cs`
- Modify: `backend/src/Watchlist.Infrastructure/TmdbTvMetadataClient.cs`
- Modify: `backend/src/Watchlist.Application/TmdbTvEnrichmentService.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TmdbTvMetadataClientTests.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TmdbTvEnrichmentServiceTests.cs`

- [ ] **Step 1: Write failing schedule/availability tests**

Require:

- show metadata exposes all positive regular season numbers;
- every regular season is fetched through `/tv/{tmdbId}/season/{number}`;
- episodes retain TMDB ID, season, episode, and nullable first-air timestamp;
- specials and malformed episodes are excluded;
- `available` when any regular season has an owned `PL` flatrate/free/ads
  offer;
- `confirmed_unavailable` only when every usable regular season is confirmed
  unavailable; and
- otherwise `uncertain`.

- [ ] **Step 2: Run focused tests and verify RED**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TmdbTv"
```

- [ ] **Step 3: Implement strict schedule enrichment**

Add:

```csharp
Task<TmdbTvSeasonDto> GetSeasonAsync(
    int tmdbId,
    int seasonNumber,
    CancellationToken cancellationToken);
```

Keep TVDB show identity from `/tv/{id}/external_ids`. Do not require TVDB
episode IDs: the worker will map Sonarr episodes by exact show TVDB plus
season/episode position. Apply bounded concurrency and retry only transient
TMDB failures; any permanently missing required regular season makes the show
uncertain rather than inventing schedule data.

- [ ] **Step 4: Run GREEN and commit**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TmdbTv"
git add backend/src backend/tests/Watchlist.Application.Tests
git commit -m "feat: enrich complete TV season schedules"
```

### Task 5: Publish source-neutral schema-v3 Mongo generations

**Files:**

- Create: `backend/src/Watchlist.Domain/TvSourceMembership.cs`
- Modify: `backend/src/Watchlist.Domain/TvShow.cs`
- Modify: `backend/src/Watchlist.Domain/TvEpisodeProgress.cs`
- Modify: `backend/src/Watchlist.Domain/TvLifecycleEvent.cs`
- Modify: `backend/src/Watchlist.Application/TvGenerationDraft.cs`
- Modify: `backend/src/Watchlist.Application/TvGenerationManifest.cs`
- Modify: `backend/src/Watchlist.Application/TvSyncService.cs`
- Modify: `backend/src/Watchlist.Infrastructure/MongoTvShowDocument.cs`
- Modify: `backend/src/Watchlist.Infrastructure/MongoTvEpisodeProgressDocument.cs`
- Modify: `backend/src/Watchlist.Infrastructure/MongoTvLifecycleEventDocument.cs`
- Modify: `backend/src/Watchlist.Infrastructure/MongoTvSyncManifestDocument.cs`
- Modify: `backend/src/Watchlist.Infrastructure/MongoTvGenerationRepository.cs`
- Modify: `backend/src/Watchlist.Infrastructure/MongoTvPublishedGenerationLoader.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TvSyncServiceTests.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/MongoTvGenerationRepositoryTests.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TvGenerationRetentionPlannerTests.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TvSnapshotValidatorTests.cs`

- [ ] **Step 1: Write failing schema-v3 publication tests**

Require:

```json
{
  "schemaVersion": "3",
  "tmdbId": 123,
  "sourceMembership": {
    "scrobWatchlist": true,
    "scrobNextUp": false
  }
}
```

Assert no required Trakt show/episode ID exists in a v3 row, source
fingerprints match, publication remains publish-last, failure preserves the
old pointer, and mixed v2/v3 generations obey the same retention invariants.

- [ ] **Step 2: Run focused tests and verify RED**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TvSyncServiceTests|FullyQualifiedName~MongoTvGeneration|FullyQualifiedName~TvGenerationRetention|FullyQualifiedName~TvSnapshotValidator"
```

- [ ] **Step 3: Implement compatible persistence**

Use TMDB ID as the v3 domain key and store explicit `schemaVersion`. Keep
nullable legacy Trakt fields only in Mongo persistence documents so retained
v2 generations remain readable; omit those fields for new v3 BSON. Add
nullable legacy manifest activity fields and required v3 Scrob evidence.
Never rewrite existing rows.

Lifecycle input uses:

```csharp
public sealed record TvSourceMembership(
    bool ScrobWatchlist,
    bool ScrobNextUp)
{
    public bool IsPresent => ScrobWatchlist || ScrobNextUp;
}
```

Build shows from `W union C union completed-history shows`, enrich through
TMDB, reduce lifecycle, stage all rows/events/manifest, validate, and publish
the pointer last. An unchanged fingerprint does not publish a duplicate
generation.

- [ ] **Step 4: Run GREEN and commit**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TvSyncServiceTests|FullyQualifiedName~MongoTvGeneration|FullyQualifiedName~TvGenerationRetention|FullyQualifiedName~TvSnapshotValidator"
git add backend/src backend/tests/Watchlist.Application.Tests
git commit -m "feat: publish Scrob schema-v3 TV generations"
```

### Task 6: Cut public reads and the worker export to source-neutral v3

**Files:**

- Modify: `backend/src/Watchlist.Application/TvBrowseDto.cs`
- Modify: `backend/src/Watchlist.Application/TvDetailsDto.cs`
- Modify: `backend/src/Watchlist.Application/TvSyncStatusDto.cs`
- Modify: `backend/src/Watchlist.Application/TvSyncResultDto.cs`
- Modify: `backend/src/Watchlist.Application/WorkerTvSnapshotDto.cs`
- Modify: `backend/src/Watchlist.Application/WorkerTvShowDto.cs`
- Modify: `backend/src/Watchlist.Application/WorkerTvEpisodeDto.cs`
- Modify: `backend/src/Watchlist.Application/TvExportService.cs`
- Modify: `backend/src/Watchlist.Application/TvStatusService.cs`
- Modify: `backend/src/Watchlist.Api/TvEndpointRouteBuilderExtensions.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TvExportServiceTests.cs`
- Modify: `backend/tests/Watchlist.Api.Tests/TvBrowseApiTests.cs`
- Modify: `backend/tests/Watchlist.Api.Tests/TvSyncApiTests.cs`
- Modify: `docs/apis/backend_api.md`
- Modify: `docs/data_models/tv_show.md`

- [ ] **Step 1: Write failing API/export contract tests**

Require schema version `3`, source membership, TMDB episode IDs and
season/episode positions, per-season availability, an aggregate
`anyRegularSeasonAvailability`, Scrob source status, and source counts.
Assert serialized v3 objects contain neither `traktId`,
`traktEpisodeId`, `traktStatus`, nor `inTraktWatchlist`.

- [ ] **Step 2: Run focused tests and verify RED**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TvExportServiceTests"
dotnet test backend\tests\Watchlist.Api.Tests\Watchlist.Api.Tests.csproj --filter "FullyQualifiedName~TvBrowseApiTests|FullyQualifiedName~TvSyncApiTests"
```

- [ ] **Step 3: Implement the v3 read contract**

Expose `sourceMembership`, source-neutral lifecycle state, `sourceStatus`,
`lastSourcePoll`, and source counts. Preserve v2 reading only for rollback and
migration endpoints; the destination export must reject v2 after cutover so a
Trakt-shaped generation cannot drive new mutations.

- [ ] **Step 4: Run GREEN, validate OKF, and commit**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TvExportServiceTests"
dotnet test backend\tests\Watchlist.Api.Tests\Watchlist.Api.Tests.csproj --filter "FullyQualifiedName~TvBrowseApiTests|FullyQualifiedName~TvSyncApiTests"
python tests/validate_okf.py
git add backend/src backend/tests docs
git commit -m "feat: expose source-neutral TV contract"
```

### Task 7: Teach the worker schema v3 and positional Sonarr episode identity

**Files:**

- Modify: `workers/vod-filter/src/models/tv_sync.py`
- Modify: `workers/vod-filter/src/clients/watchlist_app_client.py`
- Modify: `workers/vod-filter/src/clients/sonarr_tv_client.py`
- Modify: `workers/vod-filter/src/services/tv_sync_collector.py`
- Modify: `workers/vod-filter/src/models/tv_destination.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_backend_client.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_sonarr_tv_client.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_sync_collector.py`

- [ ] **Step 1: Write failing v3 parser and Sonarr mapping tests**

Require the parser to reject schema v2, Trakt-shaped required fields,
duplicate TMDB/TVDB identities, specials in regular seasons, and invalid source
membership. Require Sonarr episode collection to map internal episode IDs by:

```text
(positive show TVDB ID, positive season number, positive episode number)
```

Reject duplicate positions, a mismatched series ID, season zero, or incomplete
episode position coverage.

- [ ] **Step 2: Run focused tests and verify RED**

```powershell
Push-Location workers\vod-filter
python -m pytest tests/vod_filter/test_tv_backend_client.py tests/vod_filter/test_sonarr_tv_client.py tests/vod_filter/test_tv_sync_collector.py -q
Pop-Location
```

- [ ] **Step 3: Implement strict parsing and positional lookup**

Replace `trakt_id`, `trakt_episode_id`, and `in_trakt_watchlist` with
`tmdb_id`, `tmdb_episode_id`, `scrob_watchlist`, and `scrob_next_up`.
Change `SonarrTvClient.get_episode_ids_by_tvdb()` to return
`dict[(seasonNumber, episodeNumber), internalEpisodeId]` after verifying the
exact parent series. Keep credentials and titles out of parser exceptions.

- [ ] **Step 4: Run GREEN and commit**

```powershell
Push-Location workers\vod-filter
python -m pytest tests/vod_filter/test_tv_backend_client.py tests/vod_filter/test_sonarr_tv_client.py tests/vod_filter/test_tv_sync_collector.py -q
Pop-Location
git add workers/vod-filter
git commit -m "feat: consume source-neutral TV generations"
```

### Task 8: Implement the approved Plex formula and bounded convergence

**Files:**

- Modify: `workers/vod-filter/src/services/tv_sync_planner.py`
- Modify: `workers/vod-filter/src/services/tv_destination_executor.py`
- Modify: `workers/vod-filter/src/services/tv_sync_policy.py`
- Modify: `workers/vod-filter/src/services/tv_sync_report.py`
- Modify: `workers/vod-filter/src/services/tv_state_store.py`
- Modify: `workers/vod-filter/src/cli.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_sync_planner.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_destination_executor.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_sync_policy.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_sync_report.py`
- Modify: `workers/vod-filter/tests/vod_filter/test_tv_workflow_simulation.py`

- [ ] **Step 1: Write failing truth-table tests**

Cover all material cases:

| `L` | `W or C` | any-season availability | Expected Plex result |
|---:|---:|---|---|
| 1 | 0 | unavailable | keep/add |
| 0 | 1 | available | keep/add |
| 0 | 1 | unavailable | remove/absent |
| 0 | 1 | uncertain | preserve existing, do not add |
| 0 | 0 | any | remove exact unambiguous row through bounded workflow |

Also prove Sonarr still selects Season 1 for an unstarted watchlist show, Next
Up season for an active show, or the next aired regular season after the last
fully completed season. Plex any-season availability must never change that
Sonarr selection.

- [ ] **Step 2: Write failing batch-safety tests**

Require additions before removals, stable positive-TVDB ordering, at most 50
Plex mutations and 25 Plex removals per fresh run, immediate persistence after
each successful action, source/destination re-collection before another batch,
and a final report-only convergence run.

- [ ] **Step 3: Run planner/executor tests and verify RED**

```powershell
Push-Location workers\vod-filter
python -m pytest tests/vod_filter/test_tv_sync_planner.py tests/vod_filter/test_tv_destination_executor.py tests/vod_filter/test_tv_sync_policy.py tests/vod_filter/test_tv_sync_report.py tests/vod_filter/test_tv_workflow_simulation.py -q
Pop-Location
```

- [ ] **Step 4: Implement the formula and gates**

Make the planner compute Plex desired state from the complete union, including
library-only shows that do not appear in Scrob. Provider uncertainty preserves
an existing exact row. Missing/conflicting identity preserves the live row.
Effective apply still requires `TV_SYNC_ENABLED=true`,
`TV_SYNC_APPLY=true`, explicit `--apply`, a fresh capable generation, and all
history/library/deletion switches false.

- [ ] **Step 5: Run GREEN and commit**

```powershell
Push-Location workers\vod-filter
python -m pytest tests/vod_filter/test_tv_sync_planner.py tests/vod_filter/test_tv_destination_executor.py tests/vod_filter/test_tv_sync_policy.py tests/vod_filter/test_tv_sync_report.py tests/vod_filter/test_tv_workflow_simulation.py -q
Pop-Location
git add workers/vod-filter
git commit -m "feat: converge Plex from Scrob and library state"
```

### Task 9: Automate retained Trakt-state migration into Scrob

**Files:**

- Create: `scripts/build-scrob-migration.py`
- Create: `scripts/apply-scrob-migration.py`
- Create: `scripts/reconcile-scrob-migration.py`
- Create: `tests/test_scrob_migration.py`
- Modify: `docs/runbooks/tv_sync_operations.md`

- [ ] **Step 1: Write failing migration tests**

Use synthetic schema-v2 export fixtures. Require:

- active `inTraktWatchlist` shows become dedicated-list series items;
- completed regular episodes become watched-history items;
- specials, missing TMDB identity, malformed episode positions, and uncertain
  rows are skipped with stable redacted reason counts;
- known timestamps are preserved and unknown timestamps remain unknown;
- duplicates collapse deterministically;
- rerunning produces the same archive and no duplicate Scrob state; and
- output/report text contains no titles, credentials, URI, or raw payload.

- [ ] **Step 2: Run migration tests and verify RED**

```powershell
python -m pytest tests/test_scrob_migration.py -q
```

- [ ] **Step 3: Build and apply the migration**

`build-scrob-migration.py` reads the protected current schema-v2 backend export
and creates Scrob's accepted import ZIP (`lists-watchlist.json` plus numbered
`watched-history-*.json`) using identity-only records.

`apply-scrob-migration.py`:

1. logs into `POST /auth/login` using mode-`0600` environment input;
2. creates or finds exactly one private `TV Watchlist` through `/lists`;
3. submits the import through Scrob's authenticated import endpoint;
4. waits for completion;
5. reads the resulting list/history/Next Up through API-key endpoints; and
6. deletes its in-memory bearer token on exit.

Never pass secrets on a command line or write them to the migration archive.

- [ ] **Step 4: Reconcile exact redacted sets**

`reconcile-scrob-migration.py` compares HMAC-SHA256 identity digests and counts
for source membership and completed regular episode tuples. It exits nonzero
for unexplained missing, additional, duplicate, or conflicting rows. The HMAC
key is supplied through a protected environment file and never printed.

- [ ] **Step 5: Run GREEN and commit**

```powershell
python -m pytest tests/test_scrob_migration.py -q
git add scripts tests/test_scrob_migration.py docs/runbooks/tv_sync_operations.md
git commit -m "feat: migrate retained TV state to Scrob"
```

### Task 10: Replace Trakt scheduling and retire its runtime surface

**Files:**

- Modify: `backend/src/Watchlist.Infrastructure/TvSyncHostedService.cs`
- Modify: `backend/src/Watchlist.Infrastructure/DependencyInjection.cs`
- Modify: `backend/src/Watchlist.Api/TvEndpointRouteBuilderExtensions.cs`
- Modify: `backend/tests/Watchlist.Application.Tests/TvSyncScheduleTests.cs`
- Modify: `backend/tests/Watchlist.Api.Tests/TraktIntegrationApiTests.cs`
- Modify: `deploy/production/backend.env.example`
- Modify: `deploy/production/compose.yaml`
- Modify: `scripts/deploy-movie-sync.sh`
- Modify: `docs/apis/backend_api.md`
- Modify: `docs/integrations/trakt.md`

- [ ] **Step 1: Write failing source-scheduler and retirement tests**

Require a five-minute Scrob fingerprint poll, six-hour scheduled full sync,
one startup jitter, non-overlap, and no duplicate generation for an unchanged
fingerprint. Require former `/api/trakt/*` routes to return HTTP `410` with
stable code `trakt_integration_retired`, without initiating OAuth or upstream
calls.

- [ ] **Step 2: Run focused tests and verify RED**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TvSyncScheduleTests"
dotnet test backend\tests\Watchlist.Api.Tests\Watchlist.Api.Tests.csproj --filter "FullyQualifiedName~TraktIntegrationApiTests"
```

- [ ] **Step 3: Replace runtime registration**

Register the Scrob client/collector and remove Trakt hosted services, OAuth
client, access-token provider, token protector, and operation coordinator from
runtime dependency injection. Remove Trakt and data-protection environment
requirements after verifying the key ring protects no other feature.

Activate `ValidateOnStart` for `ScrobOptions` in this task, after the production
Scrob configuration is present. Task 3 intentionally keeps validation lazy so
the held Trakt runtime can still start without Scrob settings.

Keep the `trakt_connections` collection and legacy code required to read v2
state through the rollback window. Do not automatically drop the collection.

- [ ] **Step 4: Run GREEN and commit**

```powershell
dotnet test backend\tests\Watchlist.Application.Tests\Watchlist.Application.Tests.csproj --filter "FullyQualifiedName~TvSyncScheduleTests"
dotnet test backend\tests\Watchlist.Api.Tests\Watchlist.Api.Tests.csproj --filter "FullyQualifiedName~TraktIntegrationApiTests"
git add backend deploy scripts docs
git commit -m "refactor: retire Trakt TV runtime"
```

### Task 11: Run full regression, security, and capacity validation

**Files:**

- Modify: `.github/workflows/movie-ci.yml`
- Modify: `tests/deployment/test_tv_phase1_deployment.py`
- Modify: `docs/runbooks/validation.md`
- Modify: `docs/reports/tv_integration_rollout.md`

- [ ] **Step 1: Add CI gates**

CI must run Scrob client/collector, schema-v3 persistence/export, mixed
retention, worker parser/planner/executor, migration, deployment policy, OKF,
and existing movie tests. Add a repository scan that rejects committed
passwords, API keys, Mongo URIs, private media fixtures, `latest` Scrob image,
or enabled destructive flags.

- [ ] **Step 2: Run all local automated validation**

```powershell
dotnet test backend\Watchlist.sln
Push-Location workers\vod-filter
python -m pytest -q
Pop-Location
python -m pytest tests -q
python tests/validate_okf.py
git diff --check
```

Expected: every command exits `0`; movie synchronization tests remain
unchanged and green.

- [ ] **Step 3: Build production artifacts**

```powershell
docker compose --env-file deploy/production/backend.env.example -f deploy/production/compose.yaml config --quiet
docker compose --env-file deploy/scrob/scrob.env.example -f deploy/scrob/compose.yaml config --quiet
dotnet publish backend/src/Watchlist.Api/Watchlist.Api.csproj -c Release
```

Expected: valid compose models and a successful Release publish.

- [ ] **Step 4: Request code review and commit fixes**

Use `superpowers:requesting-code-review`, address all correctness and safety
findings, rerun Step 2, then commit:

```powershell
git add .github tests docs
git commit -m "test: gate Scrob TV source rollout"
```

### Task 12: Execute the guarded production cutover and clean up

**Files:**

- Modify: `docs/reports/tv_integration_rollout.md`
- Modify: `docs/runbooks/tv_sync_operations.md`

- [ ] **Step 1: Prepare an isolated exact-SHA release**

Use `superpowers:using-git-worktrees` to create a temporary worktree from the
reviewed commit. Push the exact SHA, require exact-SHA CI, and record only the
SHA/check names. Keep `watchlist-deploy.timer` inactive and destination apply
false.

- [ ] **Step 2: Re-verify backups before mutation**

Verify the existing Mongo dump checksums and restore evidence. Create and
restore-verify a fresh Scrob backup. This is the required exact-image
integration smoke: execute the real backup and isolated restore scripts against
the approved immutable Scrob image on the deployment host, require both health
phases, database replacement with `pg_restore --exit-on-error`, matching
database/app counts, and complete labeled temporary-resource cleanup. Local
stateful shell tests do not satisfy this host gate. Back up worker SQLite.
Confirm the prior API SHA, compose configuration, environment-file modes, and
rollback commands.

- [ ] **Step 3: Dark-deploy and bootstrap Scrob**

Deploy Scrob independently, create the operator and private `TV Watchlist`
automatically, connect Plex pull/history ingestion, and prove:

- Scrob/API health remain green;
- registration is disabled;
- Sonarr/Radarr/Plex-Watchlist push is absent;
- one automatic Plex completed-play poll succeeds;
- 24-hour projected disk growth fits the free-space gate; and
- host memory/CPU do not breach the runbook thresholds.

If resource gates fail, keep production on the previous API and move Scrob to
another approved LAN host.

- [ ] **Step 4: Migrate and reconcile retained state**

Build, apply, and reconcile the migration using protected environment files.
Require exact redacted membership and completed-episode tuple reconciliation.
Preserve the retained v2 Mongo generation and backup.

- [ ] **Step 5: Deploy schema v3 in shadow mode**

Deploy the reviewed API/worker SHA with worker report-only. Trigger a protected
full TV sync. Require:

- matching Scrob before/after fingerprints;
- one valid current v3 manifest and pointer;
- complete read endpoints and schema-v3 export;
- no malformed or uncertain counts increased unexpectedly;
- 2 legacy/non-generation Mongo rows preserved;
- at most 48 valid manifests including current;
- no expired valid noncurrent manifest beyond the inclusive seven-day bound;
- Atlas logical data plus indexes below 180 MiB; and
- healthy API, worker collection, Scrob, Plex, Sonarr, Radarr, and movie sync.

- [ ] **Step 6: Review report, apply bounded batches, and converge**

Inspect redacted counts/reasons, then arm the already-approved worker gates.
Apply additions before removals, at most 50 Plex mutations and 25 removals per
fresh run. Re-collect all source/destination state between batches. Require a
final report-only run with no remaining actionable mutations.

- [ ] **Step 7: Observe and close the rollback window**

Observe at least 24 hours of automatic Plex-to-Scrob progress, five-minute
source polls, six-hour generations, worker reports, retention, Atlas capacity,
and movie health. During this window, keep the v2 generation,
`trakt_connections`, verified backups, and prior release available.

- [ ] **Step 8: Retire protected Trakt state and restore automation**

After explicit operator acceptance of the retained/migrated state:

1. take one final Mongo backup;
2. remove only the obsolete `trakt_connections` collection and Trakt secrets;
3. remove the unused data-protection key ring after confirming no consumer;
4. re-enable `watchlist-deploy.timer`;
5. remove temporary remote migration/probe files;
6. remove the dedicated temporary SSH public/private key;
7. remove ignored `.artifacts/codex-*` helpers;
8. remove the temporary Scrob source clone;
9. remove the temporary implementation worktree; and
10. record concise redacted evidence in the rollout ledger.

- [ ] **Step 9: Final verification**

From clean checkouts and production read-only probes, rerun the full automated
suite and verify API/worker/Scrob health, exact deployed SHA, timer state,
backups, v3 pointer, retention, capacity, and zero actionable final report.
Use `superpowers:verification-before-completion` before reporting success.
