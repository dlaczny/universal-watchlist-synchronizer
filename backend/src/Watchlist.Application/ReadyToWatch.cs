namespace Watchlist.Application;

/// <param name="Key">Stable name of a movie or of one season of a series.</param>
public sealed record ReadyTitle(string Key, string Title);

/// <param name="Known">Titles that were complete before, so they are not announced again.</param>
/// <param name="Waiting">Titles to announce, for example after the night.</param>
public sealed record ReadyToWatchState(IReadOnlyList<string> Known, IReadOnlyList<ReadyTitle> Waiting);

public interface IReadyToWatchRepository
{
    /// <summary>Returns null until the first run.</summary>
    Task<ReadyToWatchState?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(ReadyToWatchState state, CancellationToken cancellationToken);
}

public interface ICompletedDownloadsClient
{
    /// <summary>Every complete movie and season, or null when they cannot all be read now.</summary>
    Task<IReadOnlyList<CompletedDownload>?> GetAsync(CancellationToken cancellationToken);
}

/// <param name="SeasonNumber">Null for a movie.</param>
public sealed record CompletedDownload(int TmdbId, string Title, int? SeasonNumber = null);

public interface IPhoneNotifier
{
    /// <summary>Returns false when the message was not accepted.</summary>
    /// <param name="link">Page to open with a tap.</param>
    Task<bool> SendAsync(string title, string message, CancellationToken cancellationToken, string? link = null);
}
