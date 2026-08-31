using System.Security.Cryptography;

namespace Watchlist.Infrastructure;

public sealed class RandomTvSyncStartupJitter : ITvSyncStartupJitter
{
    public TimeSpan GetDelay(TimeSpan maximumDelay)
    {
        if (maximumDelay < TimeSpan.Zero || maximumDelay.TotalMilliseconds > int.MaxValue - 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumDelay));
        }

        int maximumMilliseconds = (int)maximumDelay.TotalMilliseconds;
        return maximumMilliseconds == 0
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(maximumMilliseconds + 1));
    }
}
