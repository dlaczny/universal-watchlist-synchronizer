using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Regularly saves episodes and movies that were watched in Plex to Trakt.</summary>
public sealed class PlexHistoryHostedService(
    EpisodeHistoryService historyService,
    PlexMovieHistoryService movieHistoryService,
    TimeProvider timeProvider,
    ILogger<PlexHistoryHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    int saved = await historyService.SaveLibraryPlaysAsync(stoppingToken);
                    if (saved > 0)
                    {
                        logger.LogInformation("Saved {Count} episodes watched in Plex to Trakt.", saved);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(
                        "Episodes watched in Plex were not saved to Trakt ({ErrorType}).",
                        exception.GetType().Name);
                }

                try
                {
                    int saved = await movieHistoryService.SaveAsync(stoppingToken);
                    if (saved > 0)
                    {
                        logger.LogInformation("Saved {Count} movies watched in Plex to Trakt.", saved);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(
                        "Movies watched in Plex were not saved to Trakt ({ErrorType}).",
                        exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
