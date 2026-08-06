namespace Watchlist.Application;

/// <summary>
/// Preserves the exact pagination envelope supplied by one Scrob history read.
/// </summary>
public sealed record ScrobHistoryPage(
    int Page,
    int PageSize,
    int TotalResults,
    int TotalPages,
    IReadOnlyList<ScrobCompletedHistoryEvent> Items)
{
    private IReadOnlyList<ScrobCompletedHistoryEvent> _items = Snapshot(Items);

    public int Page { get; init; } = Page > 0
        ? Page
        : throw new ArgumentOutOfRangeException(nameof(Page));

    public int PageSize { get; init; } = PageSize > 0
        ? PageSize
        : throw new ArgumentOutOfRangeException(nameof(PageSize));

    public int TotalResults { get; init; } = TotalResults >= 0
        ? TotalResults
        : throw new ArgumentOutOfRangeException(nameof(TotalResults));

    public int TotalPages { get; init; } = TotalPages > 0
        ? TotalPages
        : throw new ArgumentOutOfRangeException(nameof(TotalPages));

    public IReadOnlyList<ScrobCompletedHistoryEvent> Items
    {
        get => _items;
        init => _items = Snapshot(value);
    }

    private static IReadOnlyList<ScrobCompletedHistoryEvent> Snapshot(
        IReadOnlyList<ScrobCompletedHistoryEvent> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Array.AsReadOnly(items.ToArray());
    }
}
