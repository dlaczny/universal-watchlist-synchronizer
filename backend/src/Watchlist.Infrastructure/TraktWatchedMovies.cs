using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Keeps the watched movies of the connected Trakt account for a while.</summary>
public sealed class TraktWatchedMovies(
    ITraktAccessTokenProvider accessTokenProvider,
    TraktTvClient client,
    TimeProvider timeProvider,
    ILogger<TraktWatchedMovies> logger) : IWatchedMoviesSource, IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim gate = new(1, 1);
    private IReadOnlySet<int> movies = new HashSet<int>();
    private DateTimeOffset refreshAt = DateTimeOffset.MinValue;

    public async Task<IReadOnlySet<int>> GetAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (timeProvider.GetUtcNow() < refreshAt)
            {
                return movies;
            }

            try
            {
                string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
                movies = (await client.GetWatchedMoviesAsync(accessToken, cancellationToken)).Keys.ToHashSet();
                refreshAt = timeProvider.GetUtcNow() + Lifetime;
                logger.LogInformation("Trakt has {Count} watched movies.", movies.Count);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The ranking is still useful without them.
                logger.LogWarning("Watched movies cannot be read from Trakt ({ErrorType}).", exception.GetType().Name);
                refreshAt = timeProvider.GetUtcNow() + RetryAfterFailure;
            }

            return movies;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        gate.Dispose();
    }
}
