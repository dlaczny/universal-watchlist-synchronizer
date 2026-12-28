using Watchlist.Domain;

namespace Watchlist.Application;

public sealed record StoredMovieRatings(
    int TmdbId,
    MovieRatings Ratings,
    string Source,
    DateTimeOffset UpdatedAt);

public interface IMovieRatingsRepository
{
    Task<IReadOnlyDictionary<int, StoredMovieRatings>> GetAllAsync(CancellationToken cancellationToken);

    Task SaveAsync(IReadOnlyList<StoredMovieRatings> ratings, CancellationToken cancellationToken);
}
