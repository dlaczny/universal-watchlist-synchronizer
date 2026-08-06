namespace Watchlist.Application;

/// <summary>
/// Represents one completed Scrob episode play by exact show and episode position.
/// </summary>
public sealed record ScrobCompletedEpisode(
    int TmdbId,
    int SeasonNumber,
    int EpisodeNumber,
    DateTimeOffset? WatchedAt)
{
    public int TmdbId { get; init; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));

    public int SeasonNumber { get; init; } = SeasonNumber >= 0
        ? SeasonNumber
        : throw new ArgumentOutOfRangeException(nameof(SeasonNumber));

    public int EpisodeNumber { get; init; } = EpisodeNumber > 0
        ? EpisodeNumber
        : throw new ArgumentOutOfRangeException(nameof(EpisodeNumber));

    public DateTimeOffset? WatchedAt { get; init; } = WatchedAt?.ToUniversalTime();
}
