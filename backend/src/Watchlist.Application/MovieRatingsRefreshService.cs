using System.Globalization;
using Watchlist.Domain;

namespace Watchlist.Application;

public interface IMovieRatingsRefreshService
{
    Task RefreshAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Refreshes ratings of watchlist and Plex movies from the first enabled source. Later sources
/// fill in for movies that the first one does not know or cannot deliver.
/// </summary>
public sealed class MovieRatingsRefreshService(
    IWatchlistReadRepository watchlistRepository,
    IPlexMovieInventoryRepository plexRepository,
    IMovieRatingsRepository ratingsRepository,
    IEnumerable<IMovieRatingsSource> sources,
    TimeProvider timeProvider) : IMovieRatingsRefreshService
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IMovieRatingsSource[] enabledSources = sources.Where(source => source.IsEnabled).ToArray();
        if (enabledSources.Length == 0)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyDictionary<int, StoredMovieRatings> stored =
            await ratingsRepository.GetAllAsync(cancellationToken);
        List<MovieRatingsRequest> pending = (await GetMoviesAsync(cancellationToken))
            .Where(movie => !stored.TryGetValue(movie.TmdbId, out StoredMovieRatings? current)
                || current.Source != enabledSources[0].Name
                || now - current.UpdatedAt > MaxAge)
            .ToList();

        foreach (IMovieRatingsSource source in enabledSources)
        {
            List<MovieRatingsRequest> unknown = [];
            bool available = true;
            foreach (MovieRatingsRequest[] batch in pending.Chunk(source.BatchSize))
            {
                IReadOnlyDictionary<int, MovieRatings>? found = available
                    ? await source.GetAsync(batch, cancellationToken)
                    : null;
                available = found is not null;
                unknown.AddRange(batch.Where(movie => found?.ContainsKey(movie.TmdbId) != true));
                if (found is { Count: > 0 })
                {
                    await ratingsRepository.SaveAsync(
                        found.Select(entry => new StoredMovieRatings(
                            entry.Key,
                            stored.TryGetValue(entry.Key, out StoredMovieRatings? older)
                                ? entry.Value.WithFallback(older.Ratings)
                                : entry.Value,
                            source.Name,
                            now)).ToArray(),
                        cancellationToken);
                }
            }

            pending = unknown;
        }
    }

    private async Task<IEnumerable<MovieRatingsRequest>> GetMoviesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<WatchlistItem> items = await watchlistRepository.GetItemsAsync(cancellationToken);
        IReadOnlyList<PlexMovieDto> plexMovies = await plexRepository.GetMoviesAsync(cancellationToken);

        return items
            .Where(item => item.MediaType == MediaType.Movie)
            .Select(item => new MovieRatingsRequest(
                int.TryParse(item.SourceId, CultureInfo.InvariantCulture, out int tmdbId) ? tmdbId : 0,
                item.Title,
                item.Year))
            .Concat(plexMovies.Select(movie => new MovieRatingsRequest(
                movie.TmdbId ?? 0,
                movie.Title,
                movie.Year)))
            .Where(movie => movie.TmdbId > 0)
            .DistinctBy(movie => movie.TmdbId);
    }
}
