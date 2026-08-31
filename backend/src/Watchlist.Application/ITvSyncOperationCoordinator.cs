namespace Watchlist.Application;

/// <summary>
/// Serializes process-local TV source collection and generation publication.
/// </summary>
public interface ITvSyncOperationCoordinator
{
    ValueTask<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken);
}
