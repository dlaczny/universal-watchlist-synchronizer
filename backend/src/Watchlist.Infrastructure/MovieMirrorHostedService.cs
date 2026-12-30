using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Copies ratings and the movie watchlist from Letterboxd to Trakt every hour.</summary>
public sealed class MovieMirrorHostedService(
    MovieMirrorService mirrorService,
    TimeProvider timeProvider,
    ILogger<MovieMirrorHostedService> logger) : BackgroundService
{
    /// <summary>The diary is saved first, so its movies are not missing for a moment.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, timeProvider, stoppingToken);
            while (true)
            {
                await RunAsync(stoppingToken);
                await Task.Delay(Interval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await mirrorService.RunAsync(preview: false, cancellationToken) is not { } result)
            {
                return;
            }

            if (result.WatchlistBlocked is not null)
            {
                logger.LogWarning("The Trakt watchlist was not copied ({Reason}).", result.WatchlistBlocked);
            }

            logger.LogInformation(
                "Letterboxd copy: {Ratings} ratings, watchlist +{Added} -{Removed}, {Missing} movies only in Trakt, {Reported} reported.",
                result.Ratings,
                result.AddedToWatchlist,
                result.RemovedFromWatchlist,
                result.Missing.Count,
                result.Reported);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Letterboxd was not copied to Trakt ({ErrorType}).", exception.GetType().Name);
        }
    }
}
