namespace Watchlist.Domain;

public sealed record TvSourceMembership(
    bool ScrobWatchlist,
    bool ScrobNextUp)
{
    public bool IsPresent => ScrobWatchlist || ScrobNextUp;
}
