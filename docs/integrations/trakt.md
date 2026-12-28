---
type: Integration
title: Trakt (Historical)
description: Historical server-side TV source and OAuth integration retained only for migration and rollback evidence.
tags:
  - trakt
  - tv
  - oauth
timestamp: 2026-08-05T00:00:00Z
version: 1.2.0
---

# Historical runtime integration retirement

This describes the default, with `Trakt:Enabled=false`. The optional source added
on 2026-12-28 is described in [Trakt TV Source](trakt_source.md).

Trakt has no live runtime registration. The backend does not bind Trakt
options, create a Trakt HTTP or OAuth client, decrypt an access token, poll a
device flow, or schedule a Trakt read. The former routes are retained only as
three exact compatibility tombstones:

| Method and route | Response |
|---|---|
| `POST /api/integrations/trakt/device/start` | `410`, `code=trakt_integration_retired` |
| `GET /api/integrations/trakt/status` | `410`, `code=trakt_integration_retired` |
| `DELETE /api/integrations/trakt/connection` | `410`, `code=trakt_integration_retired` |

The response is independent of sync-key presence and performs no redirect,
token, upstream, or database operation. Unrelated integration routes are not
shadowed.

# Preserved Rollback Evidence

Trakt was the Phase 1 authority for TV watchlist membership, watched progress,
episode/season schedules, and show status. It is not an approved runtime
dependency after the 2026-08-05 Scrob source-replacement decision. The OAuth,
API, connection, and rate-limit material below is historical implementation
and rollback evidence; it must not authorize a new Trakt call, OAuth flow, or
deployment attempt. Retain the legacy types, protected `trakt_connections`
collection, schema-v2 generations, verified Mongo backup, and prior release
only through the Scrob migration and rollback window. The v3 runtime does not
automatically read, alter, or drop `trakt_connections`;
`MongoDb:TraktConnectionsCollectionName` remains solely so the legacy shape
and a prior release can be interpreted.

The cutover order is mandatory:

1. complete and verify the protected Task 9 schema-v2 capture;
2. deploy and reconcile Scrob plus the v3-only backend while preserving that
   capture, `trakt_connections`, backup, and prior release;
3. observe the full rollback window; and
4. only after explicit operator acceptance, take a final backup and separately
   remove the obsolete collection and host key-ring data.

The ASP.NET Data Protection key ring had no consumer outside Trakt token
protection. It is no longer a v3 image, Compose, or environment requirement.
Existing host key data is not automatically deleted because a prior-release
rollback may still need it during the rollback window.

Scrob is the runtime TV source. See the approved [Scrob TV source replacement
design](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
and its [implementation
plan](../superpowers/plans/2026-08-05-scrob-tv-source-replacement.md).

## Historical OAuth And API Lifecycle (Do Not Execute During Hold)

Do not execute this lifecycle during the current rollback hold. It documents
the retained connection shape solely so migration and rollback evidence can be
interpreted safely.

The historical backend used Trakt's device flow. Every `/api/integrations/*` route,
including the otherwise read-only Trakt status route, requires the sync key.
Those protected routes start a device authorization, expose only the one-time
user code in that start response, report safe connection status, and can
explicitly disconnect the singleton connection. Device code, access token,
refresh token, client secret, and protected ciphertext are never returned by
status or written to logs.

Every Trakt request includes the required `trakt-api-version: 2` and
`trakt-api-key` headers; the API key value is the configured Client ID and is
kept server-side with the rest of the integration configuration. Requests also
identify the backend with a stable User-Agent so Trakt's Cloudflare edge does
not reject the server-side device flow as an anonymous automated request.

MongoDB stores the singleton connection in `trakt_connections` after values
are protected with the persistent ASP.NET Data Protection key ring. The
key-ring hosted service validates a writable key-ring before the service is
ready; Production requires an absolute persistent path. A restart can decrypt
the connection only with the original key-ring and application name. An
unreadable connection was recovered by reconnecting. Repository-wide consumer
inspection found no non-Trakt protected state; retained key data matters only
to a prior Trakt-capable release during the rollback window.

## Historical Complete Reads

The client reads `last_activities`, the entire show watchlist, watched show
progress, detailed per-show progress, full season schedules (including S00
identity-only specials), and full show metadata. Watchlist and progress reads
preserve Trakt's exact `X-Pagination-Page-Count` and request page size in the
generation manifest. Malformed, duplicate, missing, or inconsistent identities
and pagination are rejected before publication.

S00 specials are advisory identity hints. A schedule with missing, conflicting,
duplicate, or malformed special identities is excluded in full; it does not
invalidate an otherwise complete source snapshot or produce a potentially
ambiguous partial special list.

Trakt's numeric `tvdb: 0` placeholder is normalized to a missing optional TVDB
identity before this special-schedule rule is applied.

For regular episodes, a Trakt episode ID and season/episode position remain the
authoritative identity. If Trakt reuses a TVDB episode ID within one collected
schedule, the later conflicting TVDB value is normalized to missing; the
complete schedule and its watched-progress position remain publishable.

The synchronizer compares the activity cursor before and after collecting the
candidate. A cursor change is a race: no candidate is published. HTTP 429 is
handled in the adapter only when Trakt supplies `Retry-After`: it pauses and
resumes the interrupted read, up to six times, without publishing a partial
candidate. A missing delay or an exhausted retry budget is reported as a typed
rate-limit failure; the hosted service logs a stable failure category and leaves
the old generation in place.

# Links

- [TV Sync Read Model](../architecture/tv_sync_read_model.md)
- [Backend API](../apis/backend_api.md)
- [TV Sync Operations](../runbooks/tv_sync_operations.md)
- [Scrob TV Source Replacement](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
- [Trakt OAuth documentation](https://docs.trakt.tv/docs/authentication-oauth)
