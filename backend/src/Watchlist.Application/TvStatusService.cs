using Watchlist.Domain;

namespace Watchlist.Application;

public sealed class TvStatusService(
    ITvGenerationRepository generationRepository,
    TimeProvider timeProvider) : ITvStatusService
{
    private static readonly IReadOnlyList<string> InitialHealthReasons =
        ["tv_generation_not_published"];

    public async Task<TvSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        PublishedTvGeneration? published = await generationRepository
            .GetPublishedAsync(cancellationToken);
        if (published is null)
        {
            return new TvSyncStatusDto(
                "not_ready",
                null,
                null,
                null,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                false,
                InitialHealthReasons);
        }

        TvGenerationManifest manifest = published.Manifest;
        if (!string.Equals(manifest.SchemaVersion, "3", StringComparison.Ordinal))
        {
            throw new TvPublishedGenerationInvalidException("tv_status_schema_v3_required");
        }

        if (manifest.SourceFingerprintAfter is null)
        {
            throw new TvPublishedGenerationInvalidException("tv_status_source_evidence_missing");
        }

        DateTimeOffset? lastScheduledFullAt = manifest.LastScheduledFullAt;
        return new TvSyncStatusDto(
            "ready",
            manifest.CompletedAt,
            lastScheduledFullAt,
            lastScheduledFullAt is DateTimeOffset publishedAt
                ? timeProvider.GetUtcNow() - publishedAt
                : null,
            manifest.WatchlistItemCount,
            manifest.CompletedHistoryItemCount,
            manifest.NextUpItemCount,
            published.Shows.Count(show => show.LifecycleState == TvLifecycleState.Active),
            published.Shows.Count(show => show.LifecycleState == TvLifecycleState.CaughtUp),
            published.Shows.Count(show => show.LifecycleState == TvLifecycleState.SourceRemoved),
            manifest.EnrichmentErrors.Count(TvEnrichmentErrorClassifier.IsProviderFailure),
            manifest.MutationCapable,
            manifest.HealthReasons);
    }
}
