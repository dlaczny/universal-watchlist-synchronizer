using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class SeriesLibraryCache(
    Func<ISeriesLibraryClient> createClient,
    TimeProvider timeProvider,
    ILogger<SeriesLibraryCache> logger) : ISeriesLibraryCache, IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim gate = new(1, 1);
    private SeriesLibrary library = SeriesLibrary.Empty;
    private DateTimeOffset refreshAt = DateTimeOffset.MinValue;

    public async Task<SeriesLibrary> GetAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (timeProvider.GetUtcNow() < refreshAt)
            {
                return library;
            }

            try
            {
                library = await createClient().GetSeriesAsync(cancellationToken);
                refreshAt = timeProvider.GetUtcNow() + Lifetime;
            }
            catch (Exception exception) when (exception is PlexUnavailableException or PlexParseException)
            {
                logger.LogWarning("Plex series cannot be read ({ErrorType}).", exception.GetType().Name);
                refreshAt = timeProvider.GetUtcNow() + RetryAfterFailure;
            }

            return library;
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
