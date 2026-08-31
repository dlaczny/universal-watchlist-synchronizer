namespace Watchlist.Infrastructure;

public interface ITvSyncStartupJitter
{
    TimeSpan GetDelay(TimeSpan maximumDelay);
}
