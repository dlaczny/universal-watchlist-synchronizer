---
type: Architecture
title: System Boundaries
description: Ownership boundaries between clients, backend persistence, external integrations, the movie and reversible TV workers, and deployment tooling.
tags:
  - architecture
  - boundaries
  - agents
timestamp: 2026-08-14T00:00:00Z
version: 0.5.1
---

# Overview

The active production paths are backend-owned movie ingestion and a
versioned, immutable TV generation. The worker owns the independently
scheduled movie and TV destination workflows.

```text
Letterboxd --\
TMDB --------+--> .NET backend --> MongoDB --> read APIs
Plex library-/          |
                       +--> complete movie snapshot
                                  |
                        Python movie worker <--> SQLite ownership/observations
                           |               |
                        Radarr        Plex watchlist

Scrob + TMDB --> .NET backend --> immutable TV generation --> read APIs / schema-v3 TV export
                                                                  |
                                                    Python TV worker --> Sonarr / Plex Watchlist

Android TV --> backend read APIs only (client work is deferred)
```

# Rules

- Letterboxd is the desired movie-watchlist source. The backend imports it and
  owns TMDB enrichment, Plex inventory matching, and MongoDB persistence.
- The deployed worker consumes the complete backend movie snapshot. It does not
  infer desired state from the filtered Radarr compatibility export.
- The worker reads live Radarr and Plex state, computes a deterministic plan,
  applies policy gates, and tracks destination rows it added or adopted.
- Downloaded Radarr files are preserved by ordinary cleanup. Only an exact
  published watched event may delete them behind the dedicated host gate.
- Plex library media is always read-only.
- Unmanaged Radarr and Plex-watchlist rows are preserved except for the exact
  watched/manual-removal authorizations defined by Production Movie Sync.
- Scrob supplies TV source/progress state; TMDB supplies exact-ID TV metadata
  and per-season Poland (`PL`) provider observations. The backend alone owns
  their credentials, generation publication, lifecycle reduction, and the
  immutable schema-v3 desired-state export. Trakt runtime registration is
  retired; only its legacy collection/types and captured schema-v2 evidence
  remain for the bounded migration and rollback window.
- Android clients call only backend read APIs and contain no integration
  credentials. Android TV feature work is deferred until explicitly requested.
- The TV worker contract reads one schema-v3 export plus live Sonarr, Plex TV-library,
  and Plex Watchlist observations. It plans deterministically and writes a
  redacted report before any destination action. Effective TV apply requires
  `TV_SYNC_ENABLED=true`, host `TV_SYNC_APPLY=true`, and an explicit `--apply`.
- Sonarr actions require an exact positive TVDB identity. Plex TV identities
  require an exact TVDB GUID, or a verified TMDB/IMDb GUID that maps to the
  same TVDB show; title/year matching is never mutation authority.
- The selected regular season controls each show: Season 1 when unstarted;
  otherwise Scrob's Next Up season, or the next aired numbered season
  after the latest fully watched season. Specials do not participate.
- Sonarr additions, selected-season monitoring, and searches are allowed only
  for a selected season confirmed unavailable in Poland. A provider `unknown`
  or `stale` observation blocks a new Sonarr action. Plex Watchlist eligibility
  does not use the selected season. It follows the complete exact-identity rule
  `desired Plex Watchlist = L union ((W union C) intersect A)`, where `L` is
  live Plex TV-library membership, `W` is Scrob-list membership, `C` is Scrob
  Next Up, and `A` is available when any regular season has a current
  owned-provider observation in PL. Provider uncertainty preserves an existing
  exact row and blocks a new add; an exact row outside the complete desired set
  may be removed only through the bounded report-first workflow.
- Existing exact Sonarr rows are report-only adoption candidates. Only a
  separately armed supervised adoption records `manual` origin, and neither
  `manual` nor `worker` origin authorizes a Sonarr removal in this release.
- Plex episode-history ingestion, Trakt history writes, Plex library mutation,
  Sonarr file/season/series removal, cleanup, and Android TV work remain out
  of scope. All history and TV cleanup switches remain false.
- GitHub validates public code without production secrets. The homelab host
  keeps runtime credentials outside its clean Git checkout.

# Component Ownership

| Component | Owns | Does not own |
|---|---|---|
| Android TV client | Read-only rendering and remote navigation. | External credentials, sync orchestration, mutations. |
| .NET backend | Source ingestion, metadata, Plex inventory, MongoDB read model, sync and export contracts. | Radarr or Plex-watchlist mutations. |
| MongoDB | Normalized movie read model, published Letterboxd lifecycle, retained protected Trakt connection for the rollback window, immutable TV generations, Plex inventory, backend sync history. | Live destination state or Scrob's PostgreSQL source data. |
| Movie and TV worker | Movie live-state collection, planning, policy, and authorized Radarr/Plex-watchlist actions; independently, TV schema-v3 collection, exact-identity planning, SQLite destination origins/audit, reports, and the gated reversible Sonarr/Plex Watchlist actions. | Backend persistence, Plex library mutation, source history writes, TV cleanup, or Sonarr file/season/series removal. |
| GitHub Actions | Tests, OKF validation, secret scanning, image-build validation. | Runtime credentials or deployment access. |
| Homelab deployer | Exact-SHA CI gate, local image build, health checks, release state, rollback. | Editing the legacy `/opt/watchlist-app` checkout. |

# Links

- [Production Movie Sync](movie_sync_production.md)
- [TV Sync Read Model](tv_sync_read_model.md)
- [Backend Service](../systems/backend_service.md)
- [VOD Filter Worker](../systems/vod_filter_worker.md)
- [Deployment Tooling](../systems/deployment_tooling.md)
