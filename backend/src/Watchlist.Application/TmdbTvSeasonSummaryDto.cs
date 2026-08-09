namespace Watchlist.Application;

/// <summary>
/// Identifies one regular season advertised by TMDB show details.
/// </summary>
public sealed record TmdbTvSeasonSummaryDto(
    int TmdbId,
    int SeasonNumber)
{
    public int TmdbId { get; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));

    public int SeasonNumber { get; } = SeasonNumber > 0
        ? SeasonNumber
        : throw new ArgumentOutOfRangeException(nameof(SeasonNumber));
}
