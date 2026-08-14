namespace Watchlist.Application;

public sealed record WorkerTvShowDto(
    int TmdbId,
    int? TvdbId,
    string? ImdbId,
    string Title,
    int? Year,
    string IdentityStatus,
    TvSourceMembershipDto SourceMembership,
    string LifecycleState,
    long LifecycleVersion,
    string SourceStatus,
    int Aired,
    int Completed,
    WorkerTvEpisodeDto? LastWatchedEpisode,
    WorkerTvEpisodeDto? NextEpisode,
    bool SonarrDesired,
    bool SonarrMonitoredDesired,
    bool PlexWatchlistDesired,
    IReadOnlyList<WorkerTvSeasonDto> Seasons,
    TvProviderAvailabilityDto PolandAvailability,
    string AnyRegularSeasonAvailability,
    IReadOnlyList<string> Blockers);
