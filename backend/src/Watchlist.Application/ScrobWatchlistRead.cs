namespace Watchlist.Application;

/// <summary>
/// Preserves the configured Scrob list metadata with its canonical series membership.
/// </summary>
public sealed record ScrobWatchlistRead(
    int ListId,
    DateTimeOffset UpdatedAt,
    int ItemCount,
    IReadOnlyList<ScrobWatchlistShow> Shows)
{
    private IReadOnlyList<ScrobWatchlistShow> _shows = Snapshot(Shows);

    public int ListId { get; init; } = ListId > 0
        ? ListId
        : throw new ArgumentOutOfRangeException(nameof(ListId));

    public DateTimeOffset UpdatedAt { get; init; } = UpdatedAt.ToUniversalTime();

    public int ItemCount { get; init; } = ItemCount >= 0
        ? ItemCount
        : throw new ArgumentOutOfRangeException(nameof(ItemCount));

    public IReadOnlyList<ScrobWatchlistShow> Shows
    {
        get => _shows;
        init => _shows = Snapshot(value);
    }

    private static IReadOnlyList<ScrobWatchlistShow> Snapshot(
        IReadOnlyList<ScrobWatchlistShow> shows)
    {
        ArgumentNullException.ThrowIfNull(shows);
        return Array.AsReadOnly(shows.ToArray());
    }
}
