namespace Watchlist.Application;

/// <summary>Saves movies that were finished in Plex to the connected Trakt account.</summary>
public sealed class PlexMovieHistoryService(
    IPlaybackClient playbackClient,
    MovieHistoryService historyService,
    TimeProvider timeProvider)
{
    /// <summary>Older plays are left alone, so a first run does not rewrite the history.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromDays(3);

    /// <summary>Plays that need no other look at Trakt.</summary>
    private readonly HashSet<MoviePlay> handled = [];

    /// <summary>Returns the number of saved plays.</summary>
    public async Task<int> SaveAsync(CancellationToken cancellationToken)
    {
        if (await playbackClient.GetAsync(cancellationToken) is not { } library)
        {
            return 0;
        }

        DateTimeOffset since = timeProvider.GetUtcNow() - Window;
        MoviePlay[] plays = library.Movies
            .SelectMany(movie => movie
                .Where(item => item is { Finished: true, InProgress: false } && item.LastPlayedAt >= since)
                .Select(item => new MoviePlay(movie.Key, item.LastPlayedAt!.Value)))
            .Where(play => !handled.Contains(play))
            .ToArray();
        IReadOnlyList<MoviePlayResult> results = await historyService.SaveAsync(plays, cancellationToken);
        handled.UnionWith(plays.Where((_, index) => results[index] != MoviePlayResult.UnknownToTrakt));
        return results.Count(result => result == MoviePlayResult.Saved);
    }
}
