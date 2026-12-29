namespace Watchlist.Application;

/// <param name="FirstWatch">
/// Whether the source says that the movie was not watched before. Then any known play is the same one.
/// </param>
public sealed record MoviePlay(int TmdbId, DateTimeOffset WatchedAt, bool FirstWatch = false);

/// <param name="WatchedAt">Null when the movie was watched on an unknown day.</param>
public sealed record PastMoviePlay(int TmdbId, DateTimeOffset? WatchedAt);

/// <param name="Saved">Plays that were saved, or that would be saved by a preview.</param>
/// <param name="UnknownToTrakt">TMDB IDs.</param>
public sealed record MovieImportResult(int Saved, int AlreadySaved, IReadOnlyList<int> UnknownToTrakt);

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

    /// <summary>Every play in the watch history, not only the last one of each movie.</summary>
    Task<IReadOnlyList<PastMoviePlay>> GetMoviePlaysAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>Adds plays in one request and returns the TMDB IDs that Trakt does not know.</summary>
    Task<IReadOnlyList<int>> AddMoviesAsync(
        string accessToken,
        IReadOnlyList<PastMoviePlay> plays,
        CancellationToken cancellationToken);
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

    private const int ImportBatchSize = 100;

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

    /// <summary>
    /// Imports an old history. It compares every play with the whole history, so an import that stopped in
    /// the middle can be started again.
    /// </summary>
    /// <param name="preview">Only counts, and saves nothing.</param>
    public async Task<MovieImportResult> ImportAsync(
        IReadOnlyList<PastMoviePlay> plays,
        bool preview,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            Dictionary<int, List<DateTimeOffset?>> known =
                (await historyClient.GetMoviePlaysAsync(accessToken, cancellationToken))
                .GroupBy(play => play.TmdbId)
                .ToDictionary(group => group.Key, group => group.Select(play => play.WatchedAt).ToList());
            List<PastMoviePlay> added = [];
            // Dated plays go first, so a movie never gets a play without a date next to one with it.
            foreach (PastMoviePlay play in plays.OrderBy(play => play.WatchedAt is null).ThenBy(play => play.WatchedAt))
            {
                if (!known.TryGetValue(play.TmdbId, out List<DateTimeOffset?>? times))
                {
                    known[play.TmdbId] = times = [];
                }

                if (play.WatchedAt is null
                    ? times.Count == 0
                    : !times.Any(time => (time - play.WatchedAt)?.Duration() < SamePlayWindow))
                {
                    times.Add(play.WatchedAt);
                    added.Add(play);
                }
            }

            List<int> unknown = [];
            if (!preview)
            {
                foreach (PastMoviePlay[] batch in ToBatches(added))
                {
                    unknown.AddRange(await historyClient.AddMoviesAsync(accessToken, batch, cancellationToken));
                }
            }

            return new MovieImportResult(
                added.Count(play => !unknown.Contains(play.TmdbId)),
                plays.Count - added.Count,
                unknown.Distinct().ToArray());
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>A movie is in a request only once.</summary>
    private static IEnumerable<PastMoviePlay[]> ToBatches(IEnumerable<PastMoviePlay> plays)
    {
        return plays
            .GroupBy(play => play.TmdbId)
            .SelectMany(movie => movie.Select((play, index) => (Play: play, Index: index)))
            .GroupBy(entry => entry.Index, entry => entry.Play)
            .SelectMany(group => group.Chunk(ImportBatchSize));
    }

    private static bool IsSamePlay(MoviePlay play, IReadOnlyDictionary<int, DateTimeOffset> plays)
    {
        return plays.TryGetValue(play.TmdbId, out DateTimeOffset watchedAt)
            && (play.FirstWatch || (play.WatchedAt - watchedAt).Duration() < SamePlayWindow);
    }
}
