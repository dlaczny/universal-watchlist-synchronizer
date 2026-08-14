namespace Watchlist.Application;

public sealed record TvDetailsDto(
    int ContractVersion,
    int TmdbId,
    string LifecycleState,
    string? LastLifecycleEvent,
    string SourceStatus,
    TvSourceMembershipDto SourceMembership,
    string IdentityStatus,
    int AiredEpisodes,
    int CompletedEpisodes,
    TvEpisodeProgressDto? LastWatchedEpisode,
    TvEpisodeProgressDto? NextEpisode,
    TvProviderAvailabilityDto Availability,
    string AnyRegularSeasonAvailability,
    TvDestinationStatusDto Destinations,
    IReadOnlyList<TvSeasonProgressDto> Seasons);
