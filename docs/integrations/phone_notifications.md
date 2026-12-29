---
type: Integration
title: Phone Notifications
description: Optional message when a movie or a whole season finished downloading.
tags:
  - radarr
  - sonarr
  - notifications
timestamp: 2026-12-29T00:00:00Z
version: 0.1.0
---

# Purpose

With `Notifications__WebhookUrl` set (`NOTIFY_WEBHOOK_URL` in the home stack),
the backend tells the phone once about each movie or whole season that finished
downloading. Without it nothing runs. The address is a secret: it is never logged.

# Behavior

- Every five minutes it reads Radarr movies with a file and Sonarr seasons with
  a file for every episode. It only reads them.
- A season with an episode still to air is left out. Specials are left out.
- The first run only remembers what is already there.
- Each title is announced once, also when its file is replaced later.
- Several titles come in one message. Messages wait for 8:00-23:00 in the time
  zone `TZ`, and are sent again when the webhook refuses them.
- When Radarr or Sonarr cannot be read, nothing changes until the next run.

The webhook gets a JSON POST with `title` and `message`. The state is the
`ready_to_watch` document in the settings collection.
