namespace Watchlist.Application;

/// <summary>
/// Preserves one operational Scrob history event ID with its canonical episode position.
/// The source event ID is coherence evidence and is not a canonical media identity.
/// </summary>
public sealed record ScrobCompletedHistoryEvent(
    int SourceEventId,
    int TmdbId,
    int SeasonNumber,
    int EpisodeNumber,
    DateTimeOffset? WatchedAt)
{
    public int SourceEventId { get; init; } = SourceEventId > 0
        ? SourceEventId
        : throw new ArgumentOutOfRangeException(nameof(SourceEventId));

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
