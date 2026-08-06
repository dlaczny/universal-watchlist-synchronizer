namespace Watchlist.Application;

public interface ITmdbTvMetadataClient
{
    Task<TmdbTvMetadataDto> GetTvMetadataAsync(int tmdbId, CancellationToken cancellationToken);

    Task<TmdbTvProviderDataDto> GetTvProvidersAsync(
        int tmdbId,
        CancellationToken cancellationToken);

    Task<TmdbTvProviderDataDto> GetSeasonProvidersAsync(
        int tmdbId,
        int seasonNumber,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets one complete regular-season schedule by exact TMDB show identity and season number.
    /// </summary>
    Task<TmdbTvSeasonDto> GetSeasonAsync(
        int tmdbId,
        int seasonNumber,
        CancellationToken cancellationToken);

    Task<TmdbWatchProviderCatalogDto> GetProviderCatalogAsync(
        CancellationToken cancellationToken);

    Task<TmdbWatchProviderRegionsDto> GetProviderRegionsAsync(
        CancellationToken cancellationToken);
}
