using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>Decides which titles were watched long enough ago. It changes nothing.</summary>
public static class WatchedCleanupRules
{
    public static readonly TimeSpan MovieAge = TimeSpan.FromDays(30);

    public static readonly TimeSpan EpisodeAge = TimeSpan.FromDays(14);

    /// <summary>
    /// Returns every title that was at least started, the first to remove at the front. A play counts
    /// only when it is newer than the file: an older one means that the title came back to be watched again.
    /// </summary>
    public static IReadOnlyList<CleanupCandidate> Evaluate(
        StoredTitles stored,
        PlaybackLibrary playback,
        IEnumerable<WatchedMovie> diary,
        IEnumerable<TvShow> shows,
        IReadOnlySet<string> kept,
        IReadOnlySet<int> watchlist,
        DateTimeOffset now)
    {
        Dictionary<int, DateTimeOffset> movies = diary
            .GroupBy(movie => movie.TmdbId)
            .ToDictionary(group => group.Key, group => group.Max(movie => movie.WatchedAt));
        Dictionary<LibraryEpisode, DateTimeOffset> episodes = shows
            .Where(show => show.TmdbId is not null)
            .SelectMany(show => show.Seasons
                .SelectMany(season => season.Episodes)
                .Where(episode => episode is { Watched: true, WatchedAt: not null })
                .Select(episode => (
                    Key: new LibraryEpisode(show.TmdbId!.Value, episode.SeasonNumber, episode.EpisodeNumber),
                    WatchedAt: episode.WatchedAt!.Value)))
            .GroupBy(episode => episode.Key)
            .ToDictionary(group => group.Key, group => group.Max(episode => episode.WatchedAt));

        return stored.Titles
            .Select(title => title.SeasonNumber is int season
                ? ToCandidate(
                    title,
                    title.Episodes
                        .Select(number => new LibraryEpisode(title.TmdbId, season, number))
                        .SelectMany(episode => playback.Episodes[episode]
                            // Only Trakt says that an episode was watched. Plex says whether it was left in the middle.
                            .Select(item => ToPlay(item with { Finished = false }, Find(episodes, episode)))
                            .DefaultIfEmpty(new Play(PlayState.None, null)))
                        .ToArray(),
                    EpisodeAge,
                    kept,
                    false,
                    now)
                : ToCandidate(
                    title,
                    playback.Movies[title.TmdbId]
                        .Select(item => ToPlay(item, Find(movies, title.TmdbId)))
                        .ToArray(),
                    MovieAge,
                    kept,
                    watchlist.Contains(title.TmdbId),
                    now))
            .OfType<CleanupCandidate>()
            .OrderBy(candidate => candidate.Status)
            .ThenByDescending(candidate => Weight(candidate, now))
            .ToArray();
    }

    /// <summary>Large titles and titles watched long ago go first.</summary>
    private static double Weight(CleanupCandidate candidate, DateTimeOffset now)
    {
        return candidate.Title.Bytes * (now - (candidate.WatchedAt ?? now)).TotalDays;
    }

    private static CleanupCandidate? ToCandidate(
        StoredTitle title,
        Play[] plays,
        TimeSpan age,
        IReadOnlySet<string> kept,
        bool onWatchlist,
        DateTimeOffset now)
    {
        if (plays.All(play => play.State == PlayState.None))
        {
            return null;
        }

        DateTimeOffset? watchedAt = plays.Max(play => play.WatchedAt);
        CleanupStatus status = kept.Contains(title.KeepKey) ? CleanupStatus.Kept
            : plays.All(play => play.State == PlayState.BeforeDownload) ? CleanupStatus.WatchedBeforeDownload
            : plays.Any(play => play.State != PlayState.Finished) ? CleanupStatus.Started
            : onWatchlist ? CleanupStatus.OnWatchlist
            : now - watchedAt < age ? CleanupStatus.WatchedRecently
            : CleanupStatus.CanBeRemoved;
        return new CleanupCandidate(title, status, watchedAt);
    }

    private static Play ToPlay(PlaybackItem item, DateTimeOffset? watchedElsewhere)
    {
        if (item.InProgress && !(watchedElsewhere > item.LastPlayedAt))
        {
            return new Play(PlayState.Started, item.LastPlayedAt);
        }

        // While playback is in progress, the last play is not the time when it was finished.
        DateTimeOffset? finishedAt = item is { Finished: true, InProgress: false } ? item.LastPlayedAt : null;
        DateTimeOffset? watchedAt = finishedAt > watchedElsewhere ? finishedAt : watchedElsewhere ?? finishedAt;
        if (watchedAt is null)
        {
            return new Play(item.Finished ? PlayState.BeforeDownload : PlayState.None, null);
        }

        // The file was opened again after it was finished, so the time counts from there.
        return watchedAt >= item.AddedAt
            ? new Play(PlayState.Finished, item.LastPlayedAt > watchedAt ? item.LastPlayedAt : watchedAt)
            : new Play(PlayState.BeforeDownload, watchedAt);
    }

    private static DateTimeOffset? Find<TKey>(Dictionary<TKey, DateTimeOffset> times, TKey key)
        where TKey : notnull
    {
        return times.TryGetValue(key, out DateTimeOffset time) ? time : null;
    }

    private enum PlayState
    {
        None,
        BeforeDownload,
        Started,
        Finished
    }

    private sealed record Play(PlayState State, DateTimeOffset? WatchedAt);
}
