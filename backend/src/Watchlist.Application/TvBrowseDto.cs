namespace Watchlist.Application;

public sealed record TvBrowseDto(
    int ContractVersion,
    int TmdbId,
    string LifecycleState,
    string? LastLifecycleEvent,
    string SourceStatus,
    TvSourceMembershipDto SourceMembership,
    string IdentityStatus,
    int AiredEpisodes,
    int CompletedEpisodes,
    TvEpisodeProgressDto? NextEpisode,
    bool SeasonCleanupPending,
    string PlexAvailability,
    TvProviderAvailabilityDto Availability,
    string AnyRegularSeasonAvailability,
    int? RelevantSeasonNumber,
    TvProviderAvailabilityDto? RelevantSeasonAvailability)
{
    public DateTimeOffset? LastWatchedAt { get; init; }

    /// <summary>Newest episodes in the library, or null when it has none.</summary>
    public LibraryAddedDto? LibraryAdded { get; init; }
}
