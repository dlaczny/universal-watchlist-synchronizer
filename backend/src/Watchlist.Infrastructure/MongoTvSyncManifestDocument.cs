using MongoDB.Bson.Serialization.Attributes;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

public sealed class MongoTvSyncManifestDocument
{
    public const string ManifestDocumentKind = "manifest";

    [BsonId]
    public string Id { get; init; } = string.Empty;

    [BsonElement("documentKind")]
    public string DocumentKind { get; init; } = ManifestDocumentKind;

    [BsonElement("generationId")]
    public string GenerationId { get; init; } = string.Empty;

    [BsonElement("schemaVersion")]
    [BsonIgnoreIfNull]
    public string? SchemaVersion { get; init; }

    [BsonElement("previousGenerationId")]
    public string? PreviousGenerationId { get; init; }

    [BsonElement("kind")]
    public TvGenerationKind Kind { get; init; }

    [BsonElement("startedAt")]
    public DateTimeOffset StartedAt { get; init; }

    [BsonElement("completedAt")]
    public DateTimeOffset CompletedAt { get; init; }

    [BsonElement("publishedAt")]
    public DateTimeOffset PublishedAt { get; init; }

    [BsonElement("lastScheduledFullAt")]
    [BsonIgnoreIfNull]
    public DateTimeOffset? LastScheduledFullAt { get; init; }

    [BsonElement("activityShowWatchlistedAt")]
    [BsonIgnoreIfNull]
    public DateTimeOffset? ActivityShowWatchlistedAt { get; init; }

    [BsonElement("activityEpisodeWatchedAt")]
    [BsonIgnoreIfNull]
    public DateTimeOffset? ActivityEpisodeWatchedAt { get; init; }

    [BsonElement("watchlistPageCount")]
    [BsonIgnoreIfNull]
    public int? WatchlistPageCount { get; init; }

    [BsonElement("watchlistItemCount")]
    public int WatchlistItemCount { get; init; }

    [BsonElement("progressPageCount")]
    [BsonIgnoreIfNull]
    public int? ProgressPageCount { get; init; }

    [BsonElement("progressItemCount")]
    [BsonIgnoreIfDefault]
    public int ProgressItemCount { get; init; }

    [BsonElement("requestContractVersion")]
    [BsonIgnoreIfNull]
    public string? RequestContractVersion { get; init; }

    [BsonElement("requestFilters")]
    [BsonIgnoreIfNull]
    public IReadOnlyDictionary<string, string>? RequestFilters { get; init; }

    [BsonElement("sourceFingerprintBefore")]
    [BsonIgnoreIfNull]
    public MongoScrobTvSourceFingerprintDocument? SourceFingerprintBefore { get; init; }

    [BsonElement("sourceFingerprintAfter")]
    [BsonIgnoreIfNull]
    public MongoScrobTvSourceFingerprintDocument? SourceFingerprintAfter { get; init; }

    [BsonElement("completedHistoryItemCount")]
    [BsonIgnoreIfNull]
    public int? CompletedHistoryItemCount { get; init; }

    [BsonElement("nextUpItemCount")]
    [BsonIgnoreIfNull]
    public int? NextUpItemCount { get; init; }

    [BsonElement("filteredNextUpIdentityHash")]
    [BsonIgnoreIfNull]
    public string? FilteredNextUpIdentityHash { get; init; }

    [BsonElement("membershipHash")]
    public string MembershipHash { get; init; } = string.Empty;

    [BsonElement("progressHash")]
    public string ProgressHash { get; init; } = string.Empty;

    [BsonElement("plexHistoryCollectedAt")]
    public DateTimeOffset? PlexHistoryCollectedAt { get; init; }

    [BsonElement("plexHistoryWatermark")]
    public DateTimeOffset? PlexHistoryWatermark { get; init; }

    [BsonElement("providerEnrichmentCompletedAt")]
    public DateTimeOffset? ProviderEnrichmentCompletedAt { get; init; }

    [BsonElement("validationStatus")]
    public string ValidationStatus { get; init; } = string.Empty;

    [BsonElement("validationFailureReasons")]
    public IReadOnlyList<string> ValidationFailureReasons { get; init; } = [];

    [BsonElement("lifecycleEventIds")]
    public IReadOnlyList<string> LifecycleEventIds { get; init; } = [];

    [BsonElement("cleanupEventIds")]
    public IReadOnlyList<string> CleanupEventIds { get; init; } = [];

    [BsonElement("mutationCapable")]
    public bool MutationCapable { get; init; }

    [BsonElement("healthReasons")]
    public IReadOnlyList<string> HealthReasons { get; init; } = [];

    [BsonElement("enrichmentErrors")]
    public IReadOnlyList<string> EnrichmentErrors { get; init; } = [];

    [BsonElement("showCount")]
    public int ShowCount { get; init; }

    [BsonElement("lifecycleEventCount")]
    public int LifecycleEventCount { get; init; }

    public static MongoTvSyncManifestDocument FromDomain(
        TvGenerationManifest manifest,
        int showCount)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        bool isV3 = string.Equals(manifest.SchemaVersion, "3", StringComparison.Ordinal);
        return new MongoTvSyncManifestDocument
        {
            Id = $"generation:{manifest.GenerationId}",
            DocumentKind = ManifestDocumentKind,
            GenerationId = manifest.GenerationId,
            SchemaVersion = isV3 ? "3" : null,
            PreviousGenerationId = manifest.PreviousGenerationId,
            Kind = manifest.Kind,
            StartedAt = manifest.StartedAt,
            CompletedAt = manifest.CompletedAt,
            PublishedAt = manifest.PublishedAt,
            LastScheduledFullAt = manifest.LastScheduledFullAt,
            ActivityShowWatchlistedAt = isV3
                ? null
                : manifest.ActivityCursor?.ShowWatchlistedAt,
            ActivityEpisodeWatchedAt = isV3
                ? null
                : manifest.ActivityCursor?.EpisodeWatchedAt,
            WatchlistPageCount = isV3 ? null : manifest.WatchlistPageCount,
            WatchlistItemCount = manifest.WatchlistItemCount,
            ProgressPageCount = isV3 ? null : manifest.ProgressPageCount,
            ProgressItemCount = isV3 ? 0 : manifest.ProgressItemCount,
            RequestContractVersion = isV3 ? null : manifest.RequestContractVersion,
            RequestFilters = isV3
                ? null
                : new SortedDictionary<string, string>(
                    manifest.RequestFilters.ToDictionary(
                        item => item.Key,
                        item => item.Value,
                        StringComparer.Ordinal),
                    StringComparer.Ordinal),
            SourceFingerprintBefore = isV3
                ? MongoScrobTvSourceFingerprintDocument.FromDomain(
                    manifest.SourceFingerprintBefore!)
                : null,
            SourceFingerprintAfter = isV3
                ? MongoScrobTvSourceFingerprintDocument.FromDomain(
                    manifest.SourceFingerprintAfter!)
                : null,
            CompletedHistoryItemCount = isV3
                ? manifest.CompletedHistoryItemCount
                : null,
            NextUpItemCount = isV3 ? manifest.NextUpItemCount : null,
            FilteredNextUpIdentityHash = isV3
                ? manifest.FilteredNextUpIdentityHash
                : null,
            MembershipHash = manifest.MembershipHash,
            ProgressHash = manifest.ProgressHash,
            PlexHistoryCollectedAt = manifest.PlexHistoryCollectedAt,
            PlexHistoryWatermark = manifest.PlexHistoryWatermark,
            ProviderEnrichmentCompletedAt = manifest.ProviderEnrichmentCompletedAt,
            ValidationStatus = manifest.ValidationStatus,
            ValidationFailureReasons = manifest.ValidationFailureReasons.ToArray(),
            LifecycleEventIds = manifest.LifecycleEventIds.ToArray(),
            CleanupEventIds = manifest.CleanupEventIds.ToArray(),
            MutationCapable = manifest.MutationCapable,
            HealthReasons = manifest.HealthReasons.ToArray(),
            EnrichmentErrors = manifest.EnrichmentErrors.ToArray(),
            ShowCount = showCount,
            LifecycleEventCount = manifest.LifecycleEventIds.Count
        };
    }

    public TvGenerationManifest ToDomain()
    {
        if (string.Equals(SchemaVersion, "3", StringComparison.Ordinal))
        {
            if (!string.Equals(DocumentKind, ManifestDocumentKind, StringComparison.Ordinal)
                || SourceFingerprintBefore is null
                || SourceFingerprintAfter is null
                || CompletedHistoryItemCount is null
                || NextUpItemCount is null
                || FilteredNextUpIdentityHash is null
                || ActivityShowWatchlistedAt is not null
                || ActivityEpisodeWatchedAt is not null
                || WatchlistPageCount is not null
                || ProgressPageCount is not null
                || ValidationFailureReasons is null
                || LifecycleEventIds is null
                || CleanupEventIds is null
                || HealthReasons is null
                || EnrichmentErrors is null)
            {
                throw new InvalidOperationException("tv_generation_manifest_invalid");
            }

            return new TvGenerationManifest(
                GenerationId,
                PreviousGenerationId,
                Kind,
                StartedAt,
                CompletedAt,
                PublishedAt,
                null,
                null,
                WatchlistItemCount,
                null,
                CompletedHistoryItemCount.Value,
                TvSnapshotValidator.ScrobRequestContractVersion,
                new SortedDictionary<string, string>(StringComparer.Ordinal),
                MembershipHash,
                ProgressHash,
                PlexHistoryCollectedAt,
                PlexHistoryWatermark,
                ProviderEnrichmentCompletedAt,
                ValidationStatus,
                ValidationFailureReasons.ToArray(),
                LifecycleEventIds.ToArray(),
                CleanupEventIds.ToArray(),
                MutationCapable,
                HealthReasons.ToArray(),
                EnrichmentErrors.ToArray())
            {
                SchemaVersion = "3",
                SourceFingerprintBefore = SourceFingerprintBefore.ToDomain(),
                SourceFingerprintAfter = SourceFingerprintAfter.ToDomain(),
                CompletedHistoryItemCount = CompletedHistoryItemCount.Value,
                NextUpItemCount = NextUpItemCount.Value,
                FilteredNextUpIdentityHash = FilteredNextUpIdentityHash,
                LastScheduledFullAt = LastScheduledFullAt
            };
        }

        if (!string.Equals(DocumentKind, ManifestDocumentKind, StringComparison.Ordinal)
            || RequestFilters is null
            || RequestContractVersion is null
            || ActivityShowWatchlistedAt is null
            || ActivityEpisodeWatchedAt is null
            || WatchlistPageCount is null
            || ProgressPageCount is null
            || FilteredNextUpIdentityHash is not null
            || ValidationFailureReasons is null
            || LifecycleEventIds is null
            || CleanupEventIds is null
            || HealthReasons is null
            || EnrichmentErrors is null)
        {
            throw new InvalidOperationException("tv_generation_manifest_invalid");
        }

        return new TvGenerationManifest(
            GenerationId,
            PreviousGenerationId,
            Kind,
            StartedAt,
            CompletedAt,
            PublishedAt,
            new TraktActivityCursor(
                ActivityShowWatchlistedAt.Value,
                ActivityEpisodeWatchedAt.Value),
            WatchlistPageCount.Value,
            WatchlistItemCount,
            ProgressPageCount.Value,
            ProgressItemCount,
            RequestContractVersion,
            new SortedDictionary<string, string>(
                RequestFilters.ToDictionary(
                    item => item.Key,
                    item => item.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal),
            MembershipHash,
            ProgressHash,
            PlexHistoryCollectedAt,
            PlexHistoryWatermark,
            ProviderEnrichmentCompletedAt,
            ValidationStatus,
            ValidationFailureReasons.ToArray(),
            LifecycleEventIds.ToArray(),
            CleanupEventIds.ToArray(),
            MutationCapable,
            HealthReasons.ToArray(),
            EnrichmentErrors.ToArray())
        {
            LastScheduledFullAt = LastScheduledFullAt
        };
    }
}
