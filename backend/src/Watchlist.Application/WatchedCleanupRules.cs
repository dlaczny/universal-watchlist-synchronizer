using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>Decides which titles were watched long enough ago. It changes nothing.</summary>
public static class WatchedCleanupRules
{
    public static readonly TimeSpan MovieAge = TimeSpan.FromDays(30);

    public static readonly TimeSpan SeasonAge = TimeSpan.FromDays(14);

    /// <summary>Removal is allowed only above this part of the disk.</summary>
    public const double MaximumUsedPart = 0.8;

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
        ILookup<(int, int?), IGrouping<LibraryEpisode, PlaybackItem>> seasons = playback.Episodes
            .ToLookup(episode => (episode.Key.SeriesTmdbId, (int?)episode.Key.SeasonNumber));

        return stored.Titles
            .Select(title => title.SeasonNumber is null
                ? ToCandidate(
                    title,
                    playback.Movies[title.TmdbId]
                        .Select(item => ToPlay(item, Find(movies, title.TmdbId)))
                        .ToArray(),
                    MovieAge,
                    kept,
                    now)
                : ToCandidate(
                    // An episode that the media server does not show may be one that was not watched.
                    title with
                    {
                        Complete = title.Complete
                            && seasons[(title.TmdbId, title.SeasonNumber)].Count() >= title.Episodes
                    },
                    seasons[(title.TmdbId, title.SeasonNumber)]
                        .SelectMany(episode => episode.Select(item => ToPlay(item, Find(episodes, episode.Key))))
                        .ToArray(),
                    SeasonAge,
                    kept,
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
            : !title.Complete ? CleanupStatus.SeasonIncomplete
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
