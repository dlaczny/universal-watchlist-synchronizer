---
type: Integration
title: Phone Notifications
description: Optional messages when a title finished downloading, and when it was watched and can be rated.
tags:
  - radarr
  - sonarr
  - notifications
timestamp: 2026-12-30T00:00:00Z
version: 0.1.0
---

# Purpose

With `Notifications__WebhookUrl` set (`NOTIFY_WEBHOOK_URL` in the home stack),
the backend tells the phone once about each movie or whole season that finished
downloading, and once about each one that was watched and can be rated. Without it nothing runs. The address is a secret: it is never logged.

# Ready to watch

- Every five minutes it reads Radarr movies with a file and Sonarr seasons with
  a file for every episode. It only reads them.
- A season with an episode still to air is left out. Specials are left out.
- The first run only remembers what is already there.
- Each title is announced once, also when its file is replaced later.
- Several titles come in one message. Messages wait for 8:00-23:00 in the time
  zone `TZ`, and are sent again when the webhook refuses them.
- When Radarr or Sonarr cannot be read, nothing changes until the next run.

# Time to rate

- Every 15 minutes it looks for movies finished in Plex, movies in the Letterboxd diary
  without a rating, and seasons with every episode watched in Trakt. Titles that
  [streaming apps](../architecture/vod_plays.md) played count when they are certain.
- Only plays from the last two days count, and more than five new titles at once are
  taken for an import, so an old history is not announced.
- Titles with a rating are left out, also when it was given while the message waited for
  the morning: movies rated in the diary or in Trakt, and seasons rated in Trakt, alone or
  as a whole series. When Trakt cannot be read, the message waits.
- Each title is announced once. The first run only remembers what is already there.
- It needs Plex and the Letterboxd feed. When one cannot be read, nothing changes.

# Missing in Letterboxd

The [copy of Letterboxd](trakt_source.md) reports movies that only Trakt has, three days
after it noticed them, so a movie that was just watched gets only the message above.

# Webhook

It gets a JSON POST with `title`, `message` and `link`. The link opens the only title of
a message to rate, in Letterboxd or Trakt, and is null otherwise. The state is in the
`ready_to_watch` and `rating_reminders` documents in the settings collection.
