namespace Watchlist.Application;

/// <summary>
/// Identifies one series in the configured Scrob watchlist.
/// </summary>
public sealed record ScrobWatchlistShow(int TmdbId)
{
    public int TmdbId { get; init; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));
}
