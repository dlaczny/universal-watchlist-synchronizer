namespace Watchlist.Application;

/// <summary>
/// Contains one complete, coherent, identity-only Scrob TV source read.
/// </summary>
public sealed record ScrobTvSourceSnapshot(
    ScrobTvSourceFingerprint Fingerprint,
    IReadOnlyList<ScrobWatchlistShow> Watchlist,
    IReadOnlyList<ScrobCompletedEpisode> CompletedEpisodes,
    IReadOnlyList<ScrobNextUpShow> NextUp)
{
    private IReadOnlyList<ScrobWatchlistShow> _watchlist = Snapshot(Watchlist);
    private IReadOnlyList<ScrobCompletedEpisode> _completedEpisodes = Snapshot(CompletedEpisodes);
    private IReadOnlyList<ScrobNextUpShow> _nextUp = Snapshot(NextUp);

    public ScrobTvSourceFingerprint Fingerprint { get; init; } =
        Fingerprint ?? throw new ArgumentNullException(nameof(Fingerprint));

    public IReadOnlyList<ScrobWatchlistShow> Watchlist
    {
        get => _watchlist;
        init => _watchlist = Snapshot(value);
    }

    public IReadOnlyList<ScrobCompletedEpisode> CompletedEpisodes
    {
        get => _completedEpisodes;
        init => _completedEpisodes = Snapshot(value);
    }

    public IReadOnlyList<ScrobNextUpShow> NextUp
    {
        get => _nextUp;
        init => _nextUp = Snapshot(value);
    }

    /// <summary>
    /// Gets the canonical identity hash of the filtered Continue Watching membership.
    /// The raw Next Up response remains represented by <see cref="Fingerprint"/>.
    /// </summary>
    public string FilteredNextUpIdentityHash =>
        ScrobTvSourceFingerprintBuilder.ComputeNextUpIdentityHash(NextUp);

    private static IReadOnlyList<T> Snapshot<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Array.AsReadOnly(items.ToArray());
    }
}
