using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>Allows requests for at most one season ahead of the watched episodes.</summary>
public sealed class SeriesRequestService(
    ISeriesDownloadClient downloadClient,
    ITvShowReadRepository tvRepository,
    RecentlyWatchedEpisodes recent)
{
    public async Task<SeriesDownloadPreviewResult> PreviewAsync(int tmdbId, CancellationToken cancellationToken)
    {
        SeriesDownloadPreviewResult result = await downloadClient.PreviewAsync(tmdbId, cancellationToken);
        return result.Preview is null
            ? result
            : result with
            {
                Preview = result.Preview with { MaxSeason = await GetMaxSeasonAsync(tmdbId, cancellationToken) }
            };
    }

    public async Task<SeriesDownloadResult> RequestSeasonAsync(
        SeriesDownloadRequest request,
        CancellationToken cancellationToken)
    {
        return request.SeasonNumber > await GetMaxSeasonAsync(request.TmdbId, cancellationToken)
            ? SeriesDownloadResult.TooFarAhead
            : await downloadClient.RequestSeasonAsync(request.TmdbId, request.SeasonNumber, cancellationToken);
    }

    private async Task<int> GetMaxSeasonAsync(int tmdbId, CancellationToken cancellationToken)
    {
        PublishedTvGeneration? published = await tvRepository.GetPublishedAsync(cancellationToken);
        TvShow? show = published?.Shows.FirstOrDefault(candidate => candidate.TmdbId == tmdbId);
        return GetMaxSeason(show is null ? null : recent.Apply(show));
    }

    /// <summary>The first season after the newest one with a watched episode, or the first season of all.</summary>
    internal static int GetMaxSeason(TvShow? show)
    {
        int[] seasons = show?.Seasons.Select(season => season.SeasonNumber).Where(number => number > 0).ToArray() ?? [];
        int watched = show?.Seasons
            .Where(season => season.SeasonNumber > 0 && season.Episodes.Any(episode => episode.Watched))
            .Select(season => season.SeasonNumber)
            .DefaultIfEmpty(0)
            .Max() ?? 0;
        // Some series number their seasons by year.
        return seasons.Where(number => number > watched).DefaultIfEmpty(watched + 1).Min();
    }
}
