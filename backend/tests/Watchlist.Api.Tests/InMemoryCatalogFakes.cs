using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Api.Tests;

internal sealed class InMemoryMovieRatingsRepository : IMovieRatingsRepository
{
    private readonly Dictionary<int, StoredMovieRatings> stored = new()
    {
        [646] = new(646, new MovieRatings(7.2, 95, 78, 3.6), "seed", DateTimeOffset.UnixEpoch)
    };

    public Task<IReadOnlyDictionary<int, StoredMovieRatings>> GetAllAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyDictionary<int, StoredMovieRatings>>(stored);
    }

    public Task SaveAsync(IReadOnlyList<StoredMovieRatings> ratings, CancellationToken cancellationToken)
    {
        foreach (StoredMovieRatings entry in ratings)
        {
            stored[entry.TmdbId] = entry;
        }

        return Task.CompletedTask;
    }
}

internal sealed class InMemoryMovieThemesRepository : IMovieThemesRepository
{
    private readonly Dictionary<int, MovieThemes> stored = new()
    {
        [646] = new(646, ["based on true story"], 645, "James Bond", new DateOnly(1962, 10, 7), DateTimeOffset.UnixEpoch)
    };

    public Task<IReadOnlyDictionary<int, MovieThemes>> GetAllAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyDictionary<int, MovieThemes>>(stored);
    }

    public Task SaveAsync(MovieThemes themes, CancellationToken cancellationToken)
    {
        stored[themes.TmdbId] = themes;
        return Task.CompletedTask;
    }
}

internal sealed class NoMovieThemesClient : IMovieThemesClient
{
    public Task<MovieThemes?> GetAsync(int tmdbId, CancellationToken cancellationToken)
    {
        return Task.FromResult<MovieThemes?>(null);
    }
}

internal sealed class InMemoryServiceSelectionRepository : IStreamingServiceSelectionRepository
{
    private IReadOnlyList<int>? selected;

    public Task<IReadOnlyList<int>?> GetAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(selected);
    }

    public Task SaveAsync(IReadOnlyList<int> providerIds, CancellationToken cancellationToken)
    {
        selected = providerIds;
        return Task.CompletedTask;
    }
}

internal sealed class SeededStreamingCatalogClient : IStreamingCatalogClient
{
    public Task<IReadOnlyList<StreamingCatalogMovie>?> SearchAsync(
        string query,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken)
    {
        if (query == "awaria")
        {
            return Task.FromResult<IReadOnlyList<StreamingCatalogMovie>?>(null);
        }

        IReadOnlyList<StreamingLink> links = providerIds.Contains(119)
            ? [new StreamingLink(119, "Amazon Prime Video", "https://app.primevideo.com/1", null, null)]
            : [];
        return Task.FromResult<IReadOnlyList<StreamingCatalogMovie>?>(
        [
            CreateMovie(603, "Matrix", "The Matrix", links),
            CreateMovie(646, "Doktor No (Matrix)", "Dr. No", []),
            CreateMovie(999, "Niezwiązany", "Unrelated", links)
        ]);
    }

    private static StreamingCatalogMovie CreateMovie(
        int tmdbId,
        string title,
        string originalTitle,
        IReadOnlyList<StreamingLink> links)
    {
        return new StreamingCatalogMovie(
            tmdbId,
            title,
            originalTitle,
            1999,
            "Opis",
            "https://images.justwatch.com/poster/1/s332/matrix.jpg",
            null,
            136,
            ["Action"],
            new MovieRatings(8.7, 83, null, null),
            links);
    }
}

internal sealed class SeededPopularTitlesClient : IPopularTitlesClient
{
    public bool IsAvailable { get; set; } = true;

    public Task<IReadOnlyList<PopularTitle>?> GetAsync(
        bool series,
        bool world,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken)
    {
        PopularTitle[] titles = series
            ? [Create(457, "Obejrzany"), Create(456, "Zaczęty"), Create(700, "Wśród nocnej ciszy"), .. world ? [Create(701, "Światowy")] : Array.Empty<PopularTitle>()]
            :
            [
                Create(1368337, "Odyseja"),
                Create(646, "Doktor No"),
                Create(1368337, "Odyseja"),
                Create(SeededWatchedMovies.TmdbId, "Kevin sam w domu"),
                Create(5, "Tylko w kinie") with { Offers = new MarketOffers([], [], []) },
                .. Enumerable.Range(9000, 30).Select(tmdbId => Create(tmdbId, $"Film {tmdbId}"))
            ];
        return Task.FromResult<IReadOnlyList<PopularTitle>?>(IsAvailable ? titles : null);
    }

    private static PopularTitle Create(int tmdbId, string title)
    {
        return new PopularTitle(
            new StreamingCatalogMovie(tmdbId, title, title, 2026, null, null, null, null, [], MovieRatings.None, []),
            new MarketOffers([], [], ["Rakuten TV"]));
    }
}

internal sealed class SeededWatchedMovies : IWatchedMoviesSource
{
    public const int TmdbId = 771;

    public Task<IReadOnlySet<int>> GetAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlySet<int>>(new HashSet<int> { TmdbId });
    }
}

internal sealed class SeededMovieSearchClient : IMovieSearchClient
{
    public Task<IReadOnlyList<StreamingCatalogMovie>?> SearchAsync(
        string query,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<StreamingCatalogMovie>?>(
        [
            new(5, "Nieznany film", "Unknown", 2001, null, null, null, null, [], MovieRatings.None, []),
            new(646, "Dr. No", "Dr. No", 1962, null, null, null, null, [], MovieRatings.None, [])
            {
                LocalizedTitle = "Doktor No"
            }
        ]);
    }
}

internal sealed class InMemoryCleanupRepository : IWatchedCleanupRepository
{
    private readonly HashSet<string> kept = [];

    public WatchedCleanupState State { get; set; } = WatchedCleanupState.Empty;

    public Task<WatchedCleanupState> GetAsync(CancellationToken cancellationToken) => Task.FromResult(State);

    public Task SaveAsync(WatchedCleanupState state, CancellationToken cancellationToken)
    {
        State = state;
        return Task.CompletedTask;
    }

    public Task<IReadOnlySet<string>> GetKeptAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<string>>(kept);

    public Task SetKeptAsync(string keepKey, bool keep, CancellationToken cancellationToken)
    {
        _ = keep ? kept.Add(keepKey) : kept.Remove(keepKey);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryRemovalRequests : IRemovalRequestRepository
{
    private readonly List<RemovalRequest> requests = [];

    public Task<IReadOnlyList<RemovalRequest>> GetRequestsAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<RemovalRequest>>(requests.ToArray());

    public Task AddRequestsAsync(IReadOnlyList<RemovalRequest> added, CancellationToken cancellationToken)
    {
        requests.AddRange(added);
        return Task.CompletedTask;
    }

    public Task RemoveRequestsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        requests.RemoveAll(request => keys.Contains(request.Key));
        return Task.CompletedTask;
    }
}
