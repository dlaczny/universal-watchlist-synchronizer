using System.Globalization;
using Watchlist.Domain;

namespace Watchlist.Application;

public interface IMovieThemesRefreshService
{
    Task RefreshAsync(CancellationToken cancellationToken);
}

/// <summary>Reads keywords and sagas of watchlist and Plex movies that are new or read long ago.</summary>
public sealed class MovieThemesRefreshService(
    IWatchlistReadRepository watchlistRepository,
    IPlexMovieInventoryRepository plexRepository,
    IMovieThemesRepository themesRepository,
    IMovieThemesClient client,
    TimeProvider timeProvider) : IMovieThemesRefreshService
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyDictionary<int, MovieThemes> stored = await themesRepository.GetAllAsync(cancellationToken);
        IReadOnlyList<WatchlistItem> items = await watchlistRepository.GetItemsAsync(cancellationToken);
        IReadOnlyList<PlexMovieDto> plexMovies = await plexRepository.GetMoviesAsync(cancellationToken);
        IEnumerable<int> pending = items
            .Where(item => item.MediaType == MediaType.Movie)
            .Select(item => int.TryParse(item.SourceId, CultureInfo.InvariantCulture, out int tmdbId) ? tmdbId : 0)
            .Concat(plexMovies.Select(movie => movie.TmdbId ?? 0))
            .Where(tmdbId => tmdbId > 0)
            .Distinct()
            .Where(tmdbId => !stored.TryGetValue(tmdbId, out MovieThemes? current)
                || now - current.UpdatedAt > MaxAge);

        foreach (int tmdbId in pending)
        {
            MovieThemes? themes = await client.GetAsync(tmdbId, cancellationToken);
            if (themes is null)
            {
                // The next movie sync continues here.
                return;
            }

            await themesRepository.SaveAsync(themes with { UpdatedAt = now }, cancellationToken);
        }
    }
}
