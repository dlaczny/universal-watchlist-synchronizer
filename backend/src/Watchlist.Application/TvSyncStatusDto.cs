namespace Watchlist.Application;

public sealed record TvSyncStatusDto(
    string SourceStatus,
    DateTimeOffset? LastSourcePoll,
    DateTimeOffset? LastCompleteGeneration,
    TimeSpan? GenerationAge,
    int ScrobWatchlistCount,
    int CompletedHistoryCount,
    int NextUpCount,
    int ActiveCount,
    int CaughtUpCount,
    int SourceRemovedCount,
    int ProviderErrorCount,
    bool MutationCapable,
    IReadOnlyList<string> HealthReasons);
