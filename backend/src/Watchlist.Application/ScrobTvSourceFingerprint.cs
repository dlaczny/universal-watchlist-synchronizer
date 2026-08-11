namespace Watchlist.Application;

/// <summary>
/// Captures the identity-only heads that prove one Scrob source read stayed coherent.
/// </summary>
public sealed record ScrobTvSourceFingerprint(
    int ListId,
    DateTimeOffset ListUpdatedAt,
    int ListItemCount,
    string ListMembershipHash,
    int HistoryTotalCount,
    ScrobCompletedHistoryEvent? NewestCompletedEvent,
    string NextUpIdentityHash)
{
    public int ListId { get; init; } = ListId > 0
        ? ListId
        : throw new ArgumentOutOfRangeException(nameof(ListId));

    public DateTimeOffset ListUpdatedAt { get; init; } =
        ScrobTvSourceEvidencePolicy.NormalizeListUpdatedAt(ListUpdatedAt);

    public int ListItemCount { get; init; } = ListItemCount >= 0
        ? ListItemCount
        : throw new ArgumentOutOfRangeException(nameof(ListItemCount));

    public string ListMembershipHash { get; init; } = NormalizeHash(
        ListMembershipHash,
        nameof(ListMembershipHash));

    public int HistoryTotalCount { get; init; } = HistoryTotalCount >= 0
        ? HistoryTotalCount
        : throw new ArgumentOutOfRangeException(nameof(HistoryTotalCount));

    public ScrobCompletedHistoryEvent? NewestCompletedEvent { get; init; } =
        ScrobTvSourceEvidencePolicy.ValidateNewestCompletedEvent(
            HistoryTotalCount,
            NewestCompletedEvent);

    public string NextUpIdentityHash { get; init; } = NormalizeHash(
        NextUpIdentityHash,
        nameof(NextUpIdentityHash));

    private static string NormalizeHash(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length != 64
            || value.Any(character => character is not (>= '0' and <= '9')
                and not (>= 'a' and <= 'f')))
        {
            throw new ArgumentException(
                "Fingerprint hashes must be lowercase SHA-256 values.",
                parameterName);
        }

        return value;
    }
}
