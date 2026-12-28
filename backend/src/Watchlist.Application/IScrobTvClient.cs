namespace Watchlist.Application;

/// <summary>
/// Reads the complete API-key-authenticated Scrob state required by TV publication.
/// </summary>
public interface IScrobTvClient : ITvSourceFingerprintReader
{
    Task<ScrobWatchlistRead> GetWatchlistAsync(
        int listId,
        CancellationToken cancellationToken);

    Task<ScrobHistoryPage> GetCompletedHistoryPageAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ScrobNextUpShow>> GetNextUpAsync(
        CancellationToken cancellationToken);
}
