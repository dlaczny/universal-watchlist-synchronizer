using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Regularly schedules and removes watched titles while the disk is too full.</summary>
public sealed class WatchedCleanupHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<CleanupOptions> options,
    TimeProvider timeProvider,
    ILogger<WatchedCleanupHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                    WatchedCleanupService cleanup = scope.ServiceProvider.GetRequiredService<WatchedCleanupService>();
                    if (!options.Value.Enabled)
                    {
                        await cleanup.ClearScheduleAsync(stoppingToken);
                        return;
                    }

                    foreach (RemovedTitle title in await cleanup.RunAsync(stoppingToken))
                    {
                        logger.LogInformation("Removed watched title {Key} ({Bytes} bytes).", title.Key, title.Bytes);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(
                        "Watched titles were not checked ({ErrorType}).",
                        exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
