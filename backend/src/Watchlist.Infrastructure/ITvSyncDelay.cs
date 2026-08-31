namespace Watchlist.Infrastructure;

public interface ITvSyncDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}
