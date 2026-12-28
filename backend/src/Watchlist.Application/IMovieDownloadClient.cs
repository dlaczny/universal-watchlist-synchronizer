namespace Watchlist.Application;

public enum MovieDownloadResult
{
    Added = 0,
    SearchStarted = 1,
    AlreadyDownloaded = 2,
    NotConfigured = 3,
    Unavailable = 4
}

public interface IMovieDownloadClient
{
    /// <summary>Adds the movie to the download manager and starts a search for it.</summary>
    Task<MovieDownloadResult> RequestAsync(int tmdbId, CancellationToken cancellationToken);

    /// <summary>Asks the download manager to read its lists now. A failure is only logged.</summary>
    Task RefreshListsAsync(CancellationToken cancellationToken);
}

public sealed record MovieDownloadRequest(int TmdbId);
