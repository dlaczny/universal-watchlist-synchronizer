namespace Watchlist.Application;

public sealed record WorkerTvSnapshotDto(
    string SchemaVersion,
    string GenerationId,
    DateTimeOffset PublishedAt,
    DateTimeOffset GeneratedAt,
    string Kind,
    int ScrobWatchlistCount,
    int CompletedHistoryCount,
    int NextUpCount,
    bool MutationCapable,
    WorkerTvDestinationSyncDto DestinationSync,
    IReadOnlyList<string> HealthReasons,
    WorkerTvPlexHistoryDto PlexHistory,
    IReadOnlyList<WorkerTvShowDto> Shows,
    IReadOnlyList<WorkerTvCleanupAuthorizationDto> CleanupAuthorizations);
