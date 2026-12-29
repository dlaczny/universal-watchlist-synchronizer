namespace Watchlist.Application;

/// <summary>Names of the services that offer a title at home, by the way of paying.</summary>
public sealed record MarketOffers(
    IReadOnlyList<string> Subscription,
    IReadOnlyList<string> Free,
    IReadOnlyList<string> RentOrBuy);

/// <param name="Title">The movie or series, with links for the chosen services.</param>
public sealed record PopularTitle(StreamingCatalogMovie Title, MarketOffers Offers);

public interface IPopularTitlesClient
{
    /// <summary>
    /// Gets the most popular movies or series of the region that can be streamed, rented, or bought, the
    /// most popular first. Titles that are only in cinemas are left out. Returns null when they cannot be read.
    /// </summary>
    Task<IReadOnlyList<PopularTitle>?> GetAsync(
        bool series,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken);
}

public sealed record PopularTitlesDto(
    IReadOnlyList<WatchlistItemDto> Movies,
    IReadOnlyList<WatchlistItemDto> Series);

/// <summary>
/// Shows what is popular now, on any service. A title that the user already has is returned as that item.
/// Movies that the user has watched are left out.
/// </summary>
public sealed class PopularTitlesService(
    IPopularTitlesClient client,
    WatchlistQueryService queryService,
    StreamingServiceSelectionService selectionService,
    ISeriesLibraryCache seriesLibrary,
    TmdbEnrichmentSettings settings)
{
    public const int Count = 20;

    /// <summary>Returns null when neither list can be read.</summary>
    public async Task<PopularTitlesDto?> GetAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<int> providerIds = await selectionService.GetSelectedIdsAsync(cancellationToken);
        Task<IReadOnlyList<PopularTitle>?> moviesTask =
            client.GetAsync(false, settings.ProviderRegion, providerIds, cancellationToken);
        IReadOnlyList<PopularTitle>? series =
            await client.GetAsync(true, settings.ProviderRegion, providerIds, cancellationToken);
        IReadOnlyList<PopularTitle>? movies = await moviesTask;
        if (movies is null && series is null)
        {
            return null;
        }

        return new PopularTitlesDto(
            Merge(movies, await queryService.GetKnownMoviesAsync(cancellationToken), ToMovie),
            await MergeSeriesAsync(series, cancellationToken));
    }

    private async Task<IReadOnlyList<WatchlistItemDto>> MergeSeriesAsync(
        IReadOnlyList<PopularTitle>? series,
        CancellationToken cancellationToken)
    {
        if (series is null)
        {
            return [];
        }

        HashSet<int> inLibrary = (await seriesLibrary.GetAsync(cancellationToken)).Episodes.Keys
            .Select(episode => episode.SeriesTmdbId)
            .ToHashSet();
        return Merge(series, await queryService.GetKnownSeriesAsync(cancellationToken), title =>
        {
            WatchlistItemDto item = StreamingSearchService.ToDto(title, "vod", "justwatch", "tv");
            return inLibrary.Contains(title.TmdbId)
                ? item with { AvailabilityStatus = "available_on_plex" }
                : item;
        });
    }

    private static WatchlistItemDto ToMovie(StreamingCatalogMovie title)
    {
        return StreamingSearchService.ToDto(title, "vod", "justwatch", "movie");
    }

    private static WatchlistItemDto[] Merge(
        IReadOnlyList<PopularTitle>? titles,
        ILookup<int, WatchlistItemDto> known,
        Func<StreamingCatalogMovie, WatchlistItemDto> toDto)
    {
        return (titles ?? [])
            .DistinctBy(title => title.Title.TmdbId)
            .Select(title => (known[title.Title.TmdbId].FirstOrDefault() ?? toDto(title.Title)) with
            {
                Offers = title.Offers
            })
            .Where(item => item.Watched != true)
            .Take(Count)
            .ToArray();
    }
}
