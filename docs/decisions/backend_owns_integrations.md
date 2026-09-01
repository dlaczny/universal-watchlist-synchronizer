---
type: Decision
title: Backend Owns Integrations
description: The backend owns source integrations and read-model credentials; the worker separately owns local destination credentials.
tags:
  - decision
  - backend
  - integrations
timestamp: 2026-09-01T00:00:00Z
version: 0.2.0
---

# Decision

Android clients call only the backend API. The backend owns Letterboxd, Scrob,
TMDB, Plex inventory, MongoDB, source sync, caching, matching, and read-only
client contracts. The movie and TV worker separately owns host-local Radarr,
Sonarr, and Plex Watchlist credentials and authorized mutations.

# Rationale

This keeps Android simple, avoids leaking credentials into APKs, and allows the
backend to serve cached data when third-party services are unavailable.

# Consequences

- Android uses backend DTOs and backend image URLs.
- Integration behavior should be testable behind interfaces or adapters.
- Backend API docs must change with client contract changes.
- Destination credentials remain in the worker host environment and never flow
  through Android or GitHub Actions.
- Scrob source credentials remain backend-only and are validated at startup.
  TV source reads publish one complete schema-v3 generation last; a client or
  worker never owns source synchronization or a partial-generation fallback.
- The former Trakt management endpoints are fixed `410 Gone` tombstones. Trakt
  collection and schema-v2 state remain only as migration and rollback
  evidence; the active backend registers no Trakt OAuth, token-protection,
  client, or scheduler service.

