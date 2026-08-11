namespace Watchlist.Application;

internal static class ScrobTvSourceEvidencePolicy
{
    internal static readonly TimeSpan MaximumClockSkew = TimeSpan.FromMinutes(5);

    internal static DateTimeOffset NormalizeListUpdatedAt(DateTimeOffset value)
    {
        if (value == default)
        {
            throw new ArgumentException(
                "The Scrob list timestamp must be present.",
                nameof(value));
        }

        return value.ToUniversalTime();
    }

    internal static ScrobCompletedHistoryEvent? ValidateNewestCompletedEvent(
        int historyTotalCount,
        ScrobCompletedHistoryEvent? newest)
    {
        bool valid = historyTotalCount == 0
            ? newest is null
            : newest is
            {
                SourceEventId: > 0,
                TmdbId: > 0,
                SeasonNumber: >= 0,
                EpisodeNumber: > 0,
                WatchedAt: DateTimeOffset watchedAt
            } && watchedAt != default;
        if (!valid)
        {
            throw new ArgumentException(
                "The Scrob completed-history head must match its total count.",
                nameof(newest));
        }

        return newest;
    }

    internal static bool IsValidAt(
        ScrobTvSourceFingerprint fingerprint,
        DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        DateTimeOffset latestAllowed = observedAt <= DateTimeOffset.MaxValue - MaximumClockSkew
            ? observedAt + MaximumClockSkew
            : DateTimeOffset.MaxValue;
        ScrobCompletedHistoryEvent? newest = fingerprint.NewestCompletedEvent;
        bool historyShapeValid = fingerprint.HistoryTotalCount == 0
            ? newest is null
            : newest is
            {
                SourceEventId: > 0,
                TmdbId: > 0,
                SeasonNumber: >= 0,
                EpisodeNumber: > 0,
                WatchedAt: DateTimeOffset watchedAt
            }
            && IsUtcNondefault(watchedAt)
            && watchedAt <= latestAllowed;
        return fingerprint.ListId > 0
            && fingerprint.ListItemCount >= 0
            && fingerprint.HistoryTotalCount >= 0
            && IsUtcNondefault(fingerprint.ListUpdatedAt)
            && fingerprint.ListUpdatedAt <= latestAllowed
            && IsLowerHexHash(fingerprint.ListMembershipHash)
            && IsLowerHexHash(fingerprint.NextUpIdentityHash)
            && historyShapeValid;
    }

    private static bool IsUtcNondefault(DateTimeOffset value)
    {
        return value != default && value.Offset == TimeSpan.Zero;
    }

    private static bool IsLowerHexHash(string? value)
    {
        return value is { Length: 64 }
            && value.All(character => character is >= '0' and <= '9'
                or >= 'a' and <= 'f');
    }
}
