namespace Watchlist.Application;

/// <param name="FirstWatch">
/// Whether the source says that the movie was not watched before. Then any known play is the same one.
/// </param>
public sealed record MoviePlay(int TmdbId, DateTimeOffset WatchedAt, bool FirstWatch = false);

public enum MoviePlayResult
{
    Saved = 0,
    AlreadySaved = 1,
    UnknownToTrakt = 2
}

public interface ITraktMovieHistoryClient
{
    /// <summary>TMDB IDs of every movie in the watch history, with the time of the last play.</summary>
    Task<IReadOnlyDictionary<int, DateTimeOffset>> GetWatchedMoviesAsync(
        string accessToken,
        CancellationToken cancellationToken);

    /// <summary>
    /// Adds a play to the account. Trakt does not detect duplicates, so send each play once.
    /// Returns false when Trakt does not know the movie.
    /// </summary>
    Task<bool> AddMovieAsync(string accessToken, MoviePlay play, CancellationToken cancellationToken);
}

/// <summary>
/// Saves watched movies to the connected Trakt account. Every source must save movies here, because the
/// same evening can come from more than one of them.
/// </summary>
public sealed class MovieHistoryService(
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktMovieHistoryClient historyClient)
{
    /// <summary>A diary entry has only a day, and may be added on the next one.</summary>
    public static readonly TimeSpan SamePlayWindow = TimeSpan.FromDays(2);

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Plays saved by this process, because Trakt may show them with a delay.</summary>
    private readonly Dictionary<int, DateTimeOffset> saved = [];

    /// <summary>
    /// Saves plays that Trakt does not have yet and returns a result for each, in the same order. When the
    /// history cannot be read, it throws and saves nothing.
    /// </summary>
    public async Task<IReadOnlyList<MoviePlayResult>> SaveAsync(
        IReadOnlyList<MoviePlay> plays,
        CancellationToken cancellationToken)
    {
        if (plays.Count == 0)
        {
            return [];
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            IReadOnlyDictionary<int, DateTimeOffset> known =
                await historyClient.GetWatchedMoviesAsync(accessToken, cancellationToken);
            MoviePlayResult[] results = new MoviePlayResult[plays.Count];
            foreach ((int index, MoviePlay play) in plays.Index().OrderBy(entry => entry.Item.WatchedAt))
            {
                if (IsSamePlay(play, known) || IsSamePlay(play, saved))
                {
                    results[index] = MoviePlayResult.AlreadySaved;
                }
                else if (await historyClient.AddMovieAsync(accessToken, play, cancellationToken))
                {
                    saved[play.TmdbId] = play.WatchedAt;
                    results[index] = MoviePlayResult.Saved;
                }
                else
                {
                    results[index] = MoviePlayResult.UnknownToTrakt;
                }
            }

            return results;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsSamePlay(MoviePlay play, IReadOnlyDictionary<int, DateTimeOffset> plays)
    {
        return plays.TryGetValue(play.TmdbId, out DateTimeOffset watchedAt)
            && (play.FirstWatch || (play.WatchedAt - watchedAt).Duration() < SamePlayWindow);
    }
}
