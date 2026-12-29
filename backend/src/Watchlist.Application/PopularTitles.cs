namespace Watchlist.Application;

/// <summary>Names of the services that offer a title at home, by the way of paying.</summary>
public sealed record MarketOffers(
    IReadOnlyList<string> Subscription,
    IReadOnlyList<string> Free,
    IReadOnlyList<string> RentOrBuy)
{
    public bool Any => Subscription.Count + Free.Count + RentOrBuy.Count > 0;
}

/// <param name="Title">The movie or series, with links for the chosen services.</param>
public sealed record PopularTitle(StreamingCatalogMovie Title, MarketOffers Offers);

public interface IPopularTitlesClient
{
    /// <summary>
    /// Gets this week's ranking of movies or series in the region or in the whole world, the most popular
    /// first. It has only titles that can be streamed, rented, or bought in the region. Returns null when
    /// the ranking cannot be read.
    /// </summary>
    Task<IReadOnlyList<PopularTitle>?> GetAsync(
        bool series,
        bool world,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken);
}

/// <summary>Movies that the user marked as watched outside this application.</summary>
public interface IWatchedMoviesSource
{
    /// <summary>Gets TMDB IDs. They are empty when the source was never reachable.</summary>
    Task<IReadOnlySet<int>> GetAsync(CancellationToken cancellationToken);
}

/// <param name="Movies">Ranking of the region.</param>
/// <param name="Series">Ranking of the region.</param>
public sealed record PopularTitlesDto(
    IReadOnlyList<WatchlistItemDto> Movies,
    IReadOnlyList<WatchlistItemDto> Series,
    IReadOnlyList<WatchlistItemDto> WorldMovies,
    IReadOnlyList<WatchlistItemDto> WorldSeries);

/// <summary>
/// Shows what is popular this week, on any service. A title that the user already has is returned as that
/// item. The next titles take the places of watched movies, of series without an episode left to watch,
/// and in the world rankings of titles that the region's ranking already shows.
/// </summary>
public sealed class PopularTitlesService(
    IPopularTitlesClient client,
    WatchlistQueryService queryService,
    StreamingServiceSelectionService selectionService,
    ISeriesLibraryCache seriesLibrary,
    TmdbEnrichmentSettings settings,
    IWatchedMoviesSource? watchedMovies = null)
{
    public const int RegionCount = 10;
    public const int WorldCount = 15;

    /// <summary>Returns null when no ranking can be read.</summary>
    public async Task<PopularTitlesDto?> GetAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<int> providerIds = await selectionService.GetSelectedIdsAsync(cancellationToken);
        IReadOnlyList<PopularTitle>?[] rankings = await Task.WhenAll(
            ReadAsync(series: false, world: false),
            ReadAsync(series: true, world: false),
            ReadAsync(series: false, world: true),
            ReadAsync(series: true, world: true));
        if (rankings.All(ranking => ranking is null))
        {
            return null;
        }

        ILookup<int, WatchlistItemDto> knownMovies = await queryService.GetKnownMoviesAsync(cancellationToken);
        ILookup<int, WatchlistItemDto> knownSeries = await queryService.GetKnownSeriesAsync(cancellationToken);
        HashSet<int> watched = await queryService.GetWatchedMovieIdsAsync(cancellationToken);
        if (watchedMovies is not null)
        {
            watched.UnionWith(await watchedMovies.GetAsync(cancellationToken));
        }

        HashSet<int> seriesInLibrary = (await seriesLibrary.GetAsync(cancellationToken)).Episodes.Keys
            .Select(episode => episode.SeriesTmdbId)
            .ToHashSet();
        WatchlistItemDto[] regionMovies = Movies(rankings[0], RegionCount, []);
        WatchlistItemDto[] regionSeries = Series(rankings[1], RegionCount, []);
        return new PopularTitlesDto(
            regionMovies,
            regionSeries,
            Movies(rankings[2], WorldCount, regionMovies),
            Series(rankings[3], WorldCount, regionSeries));

        Task<IReadOnlyList<PopularTitle>?> ReadAsync(bool series, bool world)
        {
            return client.GetAsync(series, world, settings.ProviderRegion, providerIds, cancellationToken);
        }

        WatchlistItemDto[] Movies(IReadOnlyList<PopularTitle>? ranking, int count, WatchlistItemDto[] shown)
        {
            return Select(ranking, title => knownMovies[title.TmdbId].FirstOrDefault()
                    ?? StreamingSearchService.ToDto(title, "vod", "justwatch"))
                .Where(item => item.Watched != true && !watched.Contains(item.TmdbId!.Value))
                .ExceptBy(shown.Select(item => item.TmdbId), item => item.TmdbId)
                .Take(count)
                .ToArray();
        }

        WatchlistItemDto[] Series(IReadOnlyList<PopularTitle>? ranking, int count, WatchlistItemDto[] shown)
        {
            return Select(ranking, title => knownSeries[title.TmdbId].FirstOrDefault()
                    ?? ToSeries(title, seriesInLibrary))
                .Where(item => !IsFinished(item.Tv))
                .ExceptBy(shown.Select(item => item.TmdbId), item => item.TmdbId)
                .Take(count)
                .ToArray();
        }
    }

    private static IEnumerable<WatchlistItemDto> Select(
        IReadOnlyList<PopularTitle>? ranking,
        Func<StreamingCatalogMovie, WatchlistItemDto> toItem)
    {
        return (ranking ?? [])
            .Where(title => title.Offers.Any)
            .DistinctBy(title => title.Title.TmdbId)
            .Select(title => toItem(title.Title) with { Offers = title.Offers });
    }

    private static WatchlistItemDto ToSeries(StreamingCatalogMovie title, HashSet<int> inLibrary)
    {
        WatchlistItemDto item = StreamingSearchService.ToDto(title, "vod", "justwatch", "tv");
        return inLibrary.Contains(title.TmdbId) ? item with { AvailabilityStatus = "available_on_plex" } : item;
    }

    /// <summary>A new episode brings the series back.</summary>
    private static bool IsFinished(TvBrowseDto? series)
    {
        return series is { AiredEpisodes: > 0 } && series.CompletedEpisodes >= series.AiredEpisodes;
    }
}
