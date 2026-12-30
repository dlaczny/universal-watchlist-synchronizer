namespace Watchlist.Application;

/// <param name="Rating">From 1 to 10.</param>
public sealed record MovieRating(int TmdbId, int Rating, DateTimeOffset? RatedAt);

/// <summary>What an export file of Letterboxd has and its public feed does not.</summary>
/// <param name="Watched">TMDB IDs of every watched movie.</param>
public sealed record LetterboxdExport(IReadOnlyList<int> Watched, IReadOnlyList<MovieRating> Ratings);

public sealed record LetterboxdExportResult(int NewWatched, int NewRatings, IReadOnlyList<int> UnknownToTrakt);

/// <param name="WatchlistItems">Null when Trakt does not tell.</param>
public sealed record TraktLimits(bool Vip, int? WatchlistItems, int? Lists, int? ListItems);

public sealed record TraktMovie(int TmdbId, string Title);

public sealed record RatedTraktMovie(int TmdbId, string Title, int Rating);

public interface ITraktMovieMirrorClient
{
    Task<TraktLimits> GetLimitsAsync(string accessToken, CancellationToken cancellationToken);

    Task<IReadOnlyList<TraktMovie>> GetWatchedMovieTitlesAsync(string accessToken, CancellationToken cancellationToken);

    Task<IReadOnlyList<RatedTraktMovie>> GetMovieRatingsAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>Replaces older ratings and returns the TMDB IDs that Trakt does not know.</summary>
    Task<IReadOnlyList<int>> RateMoviesAsync(
        string accessToken,
        IReadOnlyList<MovieRating> ratings,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TraktMovie>> GetWatchlistMoviesAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>Series and seasons, which share the limit with movies.</summary>
    Task<int> CountOtherWatchlistItemsAsync(string accessToken, CancellationToken cancellationToken);

    Task AddToWatchlistAsync(string accessToken, IReadOnlyList<int> tmdbIds, CancellationToken cancellationToken);

    Task RemoveFromWatchlistAsync(string accessToken, IReadOnlyList<int> tmdbIds, CancellationToken cancellationToken);
}

/// <summary>A movie that Trakt has and Letterboxd does not.</summary>
/// <param name="Key">"watched:", "rated:" or "list:" with the TMDB ID.</param>
public sealed record MissingMovie(string Key, string Title, DateTimeOffset Since);

/// <param name="HasExport">Without an export most watched movies would look missing in Letterboxd.</param>
/// <param name="Watched">TMDB IDs of movies that are watched in Letterboxd.</param>
/// <param name="Ratings">Ratings that were copied, by TMDB ID.</param>
/// <param name="Listed">Movies that were copied to the Trakt watchlist and are still on the one in Letterboxd.</param>
/// <param name="Missing">Movies that wait for a message.</param>
/// <param name="Reported">Keys of movies that the phone was told about.</param>
public sealed record MovieMirrorState(
    bool HasExport,
    IReadOnlySet<int> Watched,
    IReadOnlyDictionary<int, int> Ratings,
    IReadOnlySet<int> Listed,
    IReadOnlyList<MissingMovie> Missing,
    IReadOnlySet<string> Reported)
{
    public static MovieMirrorState Empty { get; } =
        new(false, new HashSet<int>(), new Dictionary<int, int>(), new HashSet<int>(), [], new HashSet<string>());
}

public interface IMovieMirrorRepository
{
    Task<MovieMirrorState> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(MovieMirrorState state, CancellationToken cancellationToken);
}

/// <param name="WatchlistBlocked">
/// Why the watchlist was left alone: "limit", "too_many_removals", "unavailable", or null.
/// </param>
/// <param name="Missing">Every movie that Trakt has and Letterboxd does not, also when it was reported.</param>
public sealed record MovieMirrorResult(
    int Ratings,
    int AddedToWatchlist,
    int RemovedFromWatchlist,
    string? WatchlistBlocked,
    int OtherWatchlistItems,
    TraktLimits? Limits,
    IReadOnlyList<MissingMovie> Missing,
    int Reported);
