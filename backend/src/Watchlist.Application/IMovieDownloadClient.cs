namespace Watchlist.Application;

public enum MovieDownloadResult
{
    Added = 0,
    SearchStarted = 1,
    AlreadyDownloaded = 2,
    NotConfigured = 3,
    Unavailable = 4
}

/// <summary>State of one requested title in the download manager.</summary>
/// <param name="Status">One of the constants in <see cref="DownloadStates"/>.</param>
/// <param name="Progress">Downloaded part in percent, only while downloading.</param>
/// <param name="MinutesLeft">Estimated time left, when the download client knows it.</param>
/// <param name="Stalled">Whether the download manager reports a problem with the download.</param>
public sealed record DownloadStatus(
    string Status,
    int? Progress = null,
    int? MinutesLeft = null,
    bool Stalled = false);

public static class DownloadStates
{
    /// <summary>Not requested.</summary>
    public const string None = "none";
    public const string Searching = "searching";
    /// <summary>Requested, but no file has been found yet.</summary>
    public const string Waiting = "waiting";
    public const string Downloading = "downloading";
    public const string Importing = "importing";
    public const string Downloaded = "downloaded";
    public const string NotConfigured = "not_configured";
    public const string Unavailable = "unavailable";
}

public interface IMovieDownloadClient
{
    /// <summary>Adds the movie to the download manager and starts a search for it.</summary>
    Task<MovieDownloadResult> RequestAsync(int tmdbId, CancellationToken cancellationToken);

    /// <summary>Reads how far a requested movie is. Changes nothing.</summary>
    Task<DownloadStatus> GetStatusAsync(int tmdbId, CancellationToken cancellationToken);

    /// <summary>Asks the download manager to read its lists now. A failure is only logged.</summary>
    Task RefreshListsAsync(CancellationToken cancellationToken);
}

public sealed record MovieDownloadRequest(int TmdbId);
