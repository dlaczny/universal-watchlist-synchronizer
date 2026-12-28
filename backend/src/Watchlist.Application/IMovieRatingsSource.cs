using Watchlist.Domain;

namespace Watchlist.Application;

public sealed record MovieRatingsRequest(int TmdbId, string Title, int? Year);

public interface IMovieRatingsSource
{
    string Name { get; }

    bool IsEnabled { get; }

    int BatchSize { get; }

    /// <summary>
    /// Returns ratings by TMDB ID, without the movies the source does not know, or null when it cannot be read.
    /// </summary>
    Task<IReadOnlyDictionary<int, MovieRatings>?> GetAsync(
        IReadOnlyList<MovieRatingsRequest> movies,
        CancellationToken cancellationToken);
}
