using Watchlist.Domain;

namespace Watchlist.Application;

public interface ITmdbTvEnrichmentService
{
    Task<TmdbTvEnrichmentResult> EnrichV3Async(
        int tmdbId,
        TvShow? previous,
        DateTimeOffset now,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<TmdbTvEnrichmentResult> EnrichAsync(
        TraktShowMetadata current,
        IReadOnlyList<int> numberedSeasonNumbers,
        TvShow? previous,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
