namespace Watchlist.Application;

public enum SeriesDownloadResult
{
    Added = 0,
    SearchStarted = 1,
    AlreadyDownloaded = 2,
    NotConfigured = 3,
    Unavailable = 4,
    NotFound = 5,
    TooFarAhead = 6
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

    /// <summary>Reads how far a requested season is. Changes nothing.</summary>
    Task<DownloadStatus> GetSeasonStatusAsync(int tmdbId, int seasonNumber, CancellationToken cancellationToken);

    /// <summary>Free space for new series after the current downloads, or null when it is not known.</summary>
    Task<long?> GetFreeBytesAsync(CancellationToken cancellationToken);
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
    IReadOnlyList<SeriesSeasonPreview> Seasons)
{
    /// <summary>Newest season that may be requested now.</summary>
    public int MaxSeason { get; init; }

    /// <summary>Size of one episode, estimated from the episodes that are already downloaded.</summary>
    public long? EstimatedEpisodeBytes { get; init; }
}

/// <summary>Episode counts are null until the series is in the download manager.</summary>
public sealed record SeriesSeasonPreview(
    int SeasonNumber,
    bool Monitored,
    int? DownloadedEpisodes,
    int? TotalEpisodes,
    bool Complete);
