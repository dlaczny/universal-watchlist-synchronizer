namespace Watchlist.Application;

public enum SeriesDownloadResult
{
    Added = 0,
    SearchStarted = 1,
    AlreadyDownloaded = 2,
    NotConfigured = 3,
    Unavailable = 4,
    NotFound = 5
}

public interface ISeriesDownloadClient
{
    /// <summary>Shows what a request would do. It never changes the download manager.</summary>
    Task<SeriesDownloadPreviewResult> PreviewAsync(int tmdbId, CancellationToken cancellationToken);

    /// <summary>Monitors one regular season and starts a search for its missing episodes.</summary>
    Task<SeriesDownloadResult> RequestSeasonAsync(
        int tmdbId,
        int seasonNumber,
        CancellationToken cancellationToken);
}

public sealed record SeriesDownloadRequest(int TmdbId, int SeasonNumber);

/// <summary>The preview is null when <paramref name="Error"/> says why it cannot be read.</summary>
public sealed record SeriesDownloadPreviewResult(SeriesDownloadPreview? Preview, SeriesDownloadResult? Error);

public sealed record SeriesDownloadPreview(
    int TmdbId,
    int TvdbId,
    string Title,
    int? Year,
    bool InSonarr,
    string QualityProfile,
    string RootFolder,
    IReadOnlyList<SeriesSeasonPreview> Seasons);

/// <summary>Episode counts are null until the series is in the download manager.</summary>
public sealed record SeriesSeasonPreview(
    int SeasonNumber,
    bool Monitored,
    int? DownloadedEpisodes,
    int? TotalEpisodes,
    bool Complete);
