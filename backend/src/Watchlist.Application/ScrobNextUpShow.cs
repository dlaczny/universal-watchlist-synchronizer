namespace Watchlist.Application;

/// <summary>
/// Identifies one Scrob Next Up show and its exact next regular episode.
/// </summary>
public sealed record ScrobNextUpShow(
    int TmdbId,
    int TmdbEpisodeId,
    int SeasonNumber,
    int EpisodeNumber)
{
    public int TmdbId { get; init; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));

    public int TmdbEpisodeId { get; init; } = TmdbEpisodeId > 0
        ? TmdbEpisodeId
        : throw new ArgumentOutOfRangeException(nameof(TmdbEpisodeId));

    public int SeasonNumber { get; init; } = SeasonNumber > 0
        ? SeasonNumber
        : throw new ArgumentOutOfRangeException(nameof(SeasonNumber));

    public int EpisodeNumber { get; init; } = EpisodeNumber > 0
        ? EpisodeNumber
        : throw new ArgumentOutOfRangeException(nameof(EpisodeNumber));
}
