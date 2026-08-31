namespace Watchlist.Infrastructure;

public sealed class TimeProviderTvSyncDelay(TimeProvider timeProvider) : ITvSyncDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        return Task.Delay(delay, timeProvider, cancellationToken);
    }
}
