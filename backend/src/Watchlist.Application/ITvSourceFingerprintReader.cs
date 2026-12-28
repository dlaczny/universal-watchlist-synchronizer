namespace Watchlist.Application;

/// <summary>
/// Reads the source state that tells the scheduler whether the TV list or progress changed.
/// Together with <see cref="IScrobTvSourceCollector"/> this is all a TV source has to provide.
/// </summary>
public interface ITvSourceFingerprintReader
{
    Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
        int listId,
        CancellationToken cancellationToken);
}
