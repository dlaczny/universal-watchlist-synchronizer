namespace Watchlist.Application;

public sealed record WorkerTvEpisodeDto(
    int TmdbEpisodeId,
    int SeasonNumber,
    int EpisodeNumber,
    int? TvdbId,
    string? Title,
    DateTimeOffset? FirstAired,
    bool Aired,
    bool Watched,
    DateTimeOffset? LastWatchedAt,
    string? PlexRatingKey,
    bool? WatchedByConfiguredPlexAccount,
    DateTimeOffset? PlexLastViewedAt);
