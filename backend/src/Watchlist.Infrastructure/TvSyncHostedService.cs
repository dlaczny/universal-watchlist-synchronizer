using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

/// <summary>
/// Polls the TV source fingerprint and publishes complete TV generations when due.
/// </summary>
public sealed class TvSyncHostedService(
    ITvSourceFingerprintReader sourceReader,
    ITvGenerationRepository generationRepository,
    ITvSyncService syncService,
    TimeProvider timeProvider,
    IOptions<ScrobOptions> options,
    ITvSyncDelay delay,
    ITvSyncStartupJitter startupJitter,
    ILogger<TvSyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ScrobOptions configured = options.Value;
        try
        {
            TimeSpan initialDelay = startupJitter.GetDelay(configured.MaximumStartupJitter);
            if (initialDelay > TimeSpan.Zero)
            {
                await delay.DelayAsync(initialDelay, stoppingToken).ConfigureAwait(false);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunCycleAsync(configured, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    LogFailure(exception);
                }

                await delay.DelayAsync(
                    configured.SourcePollInterval,
                    stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunCycleAsync(
        ScrobOptions configured,
        CancellationToken cancellationToken)
    {
        PublishedTvGeneration? published = await generationRepository
            .GetPublishedAsync(cancellationToken)
            .ConfigureAwait(false);
        DateTimeOffset now = timeProvider.GetUtcNow().ToUniversalTime();
        TvGenerationKind? scheduled = TvSyncSchedule.Decide(
            published?.Manifest,
            published?.Manifest.SourceFingerprintAfter,
            now,
            configured.FullSyncInterval);
        if (scheduled == TvGenerationKind.ScheduledFull)
        {
            await syncService.SyncAsync(
                TvGenerationKind.ScheduledFull,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        ScrobTvSourceFingerprint currentFingerprint = await sourceReader
            .GetFingerprintAsync(configured.ListId, cancellationToken)
            .ConfigureAwait(false);
        TvGenerationKind? activity = TvSyncSchedule.Decide(
            published?.Manifest,
            currentFingerprint,
            now,
            configured.FullSyncInterval);
        if (activity == TvGenerationKind.ActivityFull)
        {
            await syncService.SyncAsync(
                TvGenerationKind.ActivityFull,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private void LogFailure(Exception exception)
    {
        string errorCode = exception switch
        {
            TvPublishedGenerationInvalidException invalid => invalid.Code,
            TvSourceSnapshotRejectedException rejected when IsStableCode(rejected.Message) =>
                rejected.Message,
            ScrobSourceRaceException => "scrob_source_race",
            ScrobSourceSnapshotRejectedException => "scrob_source_snapshot_rejected",
            ScrobSourceMalformedException => "scrob_parse_error",
            ScrobSourceUnavailableException => "scrob_unavailable",
            TmdbUnavailableException => "tmdb_unavailable",
            TmdbParseException => "tmdb_parse_error",
            TvGenerationRetentionException => "tv_generation_retention_failed",
            MongoException => "mongo_unavailable",
            _ => "tv_sync_unexpected"
        };
        logger.LogWarning(
            "TV refresh failed with code {ErrorCode} and exception type {ExceptionType}.",
            errorCode,
            exception.GetType().Name);
    }

    private static bool IsStableCode(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.All(character => character is >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '_');
    }
}
