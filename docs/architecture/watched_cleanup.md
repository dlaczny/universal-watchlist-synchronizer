---
type: Architecture
title: Watched Cleanup
description: Optional deletion of watched movies and seasons when the disk is nearly full, a week after a notice.
tags:
  - radarr
  - sonarr
  - plex
  - cleanup
timestamp: 2026-12-29T00:00:00Z
version: 0.1.0
---

# Purpose

With `Cleanup:Enabled=true` the backend frees disk space by deleting files of
watched titles through Radarr and Sonarr. It is off by default. The files are
deleted for good, so turn it on only with the user's explicit approval. While it
is off, nothing is scheduled, announced, or deleted, and the preview still works.

# Rules

A title can be deleted when all of this is true:

- The disk with the movies is more than 80% full. Only as much is deleted as is
  needed to get back to 80%. The largest titles that were watched the longest ago
  go first (size times days since the last play).
- A movie was watched at least 30 days ago. A season was watched in full, and its
  last play was at least 14 days ago. Each season counts separately.
- It was watched after its file was added to Plex. An older play means that the
  title was downloaded to be watched again.
- Nothing was stopped in the middle. Playback that stopped in the last 20% stopped
  during the credits, but it does not count as watched by itself.
- The season has a file for every episode, Plex shows all of them, and no episode is
  still to air. Specials are left alone.
- The user did not press "Keep", which protects a movie or a whole series.
- It can be downloaded again (see below).

Plays come from Plex, from the published TV generation (Trakt), and for movies from
the public Letterboxd diary feed. A movie that only left the Letterboxd watchlist
does not count as watched. Titles that Radarr and Sonarr do not manage are never deleted.

# Download Again

Radarr or Sonarr searches its indexers. At least two different releases must have
10 or more seeders and no rejection other than the existing file, so with a wanted
quality and size. For a season only whole-season releases count. A title without
them is hard to replace: it stays, and the next search is a week later. A failed
search also leaves the title in place. One run makes at most five searches.

# Schedule

1. Every hour the backend applies the rules. Titles to delete get on the schedule.
2. The phone gets one [notification](../integrations/phone_notifications.md) between
   8:00 and 23:00. The week starts only when the webhook accepted it, so without a
   webhook nothing is ever deleted.
3. The app shows the titles on the "To be deleted" shelf, and "Keep" on title pages.
4. After seven days all rules, the search, and the disk usage are checked again.
   When the disk is no longer over 80%, the schedule is cleared.
5. The title stops being monitored first. The files are deleted only when Radarr or
   Sonarr confirms that and has no running download of it.

When any source cannot be read, except the diary, the run changes nothing.

A deleted movie or series stays in Radarr or Sonarr without monitoring, so imported
lists do not download it again. [Automatic seasons](../integrations/sonarr.md) skip
deleted seasons. A download that the user starts in the app still works.

# Watched Shelf

Whatever the disk usage is, the app moves watched movies in Plex from every other row
and filter to the "Watched" shelf. Search still finds them. A movie counts as watched
when Plex says so, or when the Letterboxd diary has it after its file was added. The
diary is stored by the hourly run, so it counts only with `Cleanup:Enabled=true`.

# State

The settings collection has two documents: `watched_cleanup` with the schedule,
deleted titles, recent searches, and diary entries, and `kept_titles`.

# Configuration

| Setting | Home stack | Default |
|---|---|---|
| `Cleanup:Enabled` | `WATCHED_CLEANUP_ENABLED` | `false` |
| `Letterboxd:DiaryUrl` | `LETTERBOXD_DIARY_URL` | empty (Plex alone counts for movies) |

# Links

- [Backend API](../apis/backend_api.md)
- [Radarr](../integrations/radarr.md)
- [Sonarr](../integrations/sonarr.md)
