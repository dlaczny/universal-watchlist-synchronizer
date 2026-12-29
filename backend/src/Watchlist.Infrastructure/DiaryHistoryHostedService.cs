using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Saves new Letterboxd diary entries to Trakt soon after the start and then once a day.</summary>
public sealed class DiaryHistoryHostedService(
    DiaryHistoryService diaryService,
    TimeProvider timeProvider,
    ILogger<DiaryHistoryHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, timeProvider, stoppingToken);
            while (true)
            {
                await Task.Delay(await RunAsync(stoppingToken) ? Interval : RetryAfterFailure, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await diaryService.SaveNewEntriesAsync(cancellationToken) is not { } results)
            {
                return false;
            }

            logger.LogInformation(
                "Letterboxd diary: saved {Saved} movies to Trakt, {Known} were there, {Unknown} are unknown to Trakt.",
                results.Count(result => result == MoviePlayResult.Saved),
                results.Count(result => result == MoviePlayResult.AlreadySaved),
                results.Count(result => result == MoviePlayResult.UnknownToTrakt));
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "The Letterboxd diary was not saved to Trakt ({ErrorType}).",
                exception.GetType().Name);
            return false;
        }
    }
}
