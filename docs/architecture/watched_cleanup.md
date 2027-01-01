---
type: Architecture
title: Watched Cleanup
description: Optional deletion of watched movies and episodes, and of files chosen in the app, a week after a notice.
tags:
  - radarr
  - sonarr
  - plex
  - cleanup
timestamp: 2026-12-29T00:00:00Z
version: 0.2.0
---

# Purpose

With `Cleanup:Enabled=true` the backend deletes files of watched movies and episodes
through Radarr and Sonarr, whatever the disk usage is. It is off by default. The files
are deleted for good, so turn it on only with the user's explicit approval. While it is
off, nothing is scheduled, announced, or deleted, and the preview still works.

# Rules

- A movie was watched at least 30 days ago, by Plex or by the Letterboxd diary. An
  entry counts from the time when it was added, so a movie seen in a cinema counts too.
  The diary feed lists only entries with a date: a movie that was only marked as
  watched, or left the watchlist, does not count.
- An episode was marked as watched in Trakt at least 14 days ago. The rest of its
  season does not matter. A file with two episodes needs both. Specials are left alone.
- It was watched after its file was added to Plex. An older play means that the
  title was downloaded to be watched again.
- It was not stopped in the middle later. Playback that stopped in the last 20% stopped
  during the credits. Every later play starts the 30 or 14 days again.
- A movie is not on the Letterboxd watchlist, because Radarr would download it again.
- The user did not press "Keep", which protects a movie or a whole series.
- It can be downloaded again (see below).

Titles that Radarr and Sonarr do not manage are never deleted.

# Download Again

Radarr or Sonarr searches its indexers. At least two different releases must have
10 or more seeders and no rejection other than the existing file, so with a wanted
quality and size. For an episode, releases of the episode and of the whole season count.
A title without them is hard to replace: it stays, and the next search is a week later. A
failed search also leaves the title in place. One run makes at most five searches, and
one search answers for a whole season.

# Schedule

1. Every hour the backend applies the rules. A watched title that passes them, except
   for the 30 or 14 days, gets on the "To be deleted" shelf of the app at once.
2. A week before the end of the 30 or 14 days the phone gets a
   [notification](../integrations/phone_notifications.md), at most once a day and
   between 8:00 and 23:00. The week starts only when the webhook accepted it, so
   without a webhook the rules never delete anything.
3. After seven days all rules and the search are checked again.
4. A movie is deleted from Radarr with its file. An episode stops being monitored
   first, and its file is deleted only when Sonarr confirms that. The series stays in
   Sonarr. A title with a running download waits.

The same run takes movies without a file out of Radarr when the Letterboxd diary says
that they were watched after they were added there. The list import only adds movies, so
Radarr would still download them. No file is deleted. A movie stays when it is on the
watchlist, marked with "Keep", or being downloaded.

When any source cannot be read, except the diary, the run changes nothing.

[Automatic seasons](../integrations/sonarr.md) skip seasons with deleted episodes. A
download that the user starts in the app still works.

# Shelf In The App

The shelf starts with the title that goes first. The page of a title shows the date, and
for a series the episodes that go on each day.

# Deleting In The App

"Delete" on a movie, series, season, or episode asks for a confirmation and puts its
files on the same shelf for seven days, without the rules above. "Keep" takes it back.
Only files that exist at that moment are chosen. Sonarr goes on downloading new
episodes. A movie that is still on the watchlist gets an import exclusion in Radarr.

# Watched Shelf

Whatever the disk usage is, the app moves watched movies in Plex from every other row
and filter to the "Watched" shelf. Search still finds them. A movie counts as watched
when Plex says so, or when the Letterboxd diary has it after its file was added. The
diary is stored by the hourly run, so it counts only with `Cleanup:Enabled=true`.

# State

The settings collection has three documents: `watched_cleanup` with the schedule,
deleted titles, recent searches, and diary entries, `kept_titles`, and
`removal_requests` with files that the user chose to delete.

# Configuration

| Setting | Home stack | Default |
|---|---|---|
| `Cleanup:Enabled` | `WATCHED_CLEANUP_ENABLED` | `false` |
| `Letterboxd:DiaryUrl` | `LETTERBOXD_DIARY_URL` | empty (Plex alone counts for movies) |

# Links

- [Backend API](../apis/backend_api.md)
- [Radarr](../integrations/radarr.md)
- [Sonarr](../integrations/sonarr.md)
