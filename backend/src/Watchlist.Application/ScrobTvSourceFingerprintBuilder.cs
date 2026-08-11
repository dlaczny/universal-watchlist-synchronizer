using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Watchlist.Application;

/// <summary>
/// Builds the canonical identity-only fingerprint for one Scrob source read.
/// </summary>
public static class ScrobTvSourceFingerprintBuilder
{
    public static ScrobTvSourceFingerprint Build(
        ScrobWatchlistRead watchlist,
        IReadOnlyList<ScrobCompletedHistoryEvent> completeHistory,
        IReadOnlyList<ScrobNextUpShow> nextUp)
    {
        ArgumentNullException.ThrowIfNull(completeHistory);
        return Build(
            watchlist,
            completeHistory.Count,
            completeHistory.FirstOrDefault(),
            nextUp);
    }

    public static ScrobTvSourceFingerprint Build(
        ScrobWatchlistRead watchlist,
        int historyTotalCount,
        ScrobCompletedHistoryEvent? newestCompletedEvent,
        IReadOnlyList<ScrobNextUpShow> nextUp)
    {
        ArgumentNullException.ThrowIfNull(watchlist);
        ArgumentNullException.ThrowIfNull(nextUp);

        return new ScrobTvSourceFingerprint(
            watchlist.ListId,
            watchlist.UpdatedAt,
            watchlist.ItemCount,
            ComputeWatchlistMembershipHash(watchlist.Shows),
            historyTotalCount,
            newestCompletedEvent,
            ComputeNextUpIdentityHash(nextUp));
    }

    internal static string ComputeWatchlistMembershipHash(
        IReadOnlyList<ScrobWatchlistShow> shows)
    {
        IEnumerable<string> canonicalRows = shows
            .OrderBy(show => show.TmdbId)
            .Select(show => show.TmdbId.ToString(CultureInfo.InvariantCulture));
        return HashCanonicalRows(canonicalRows);
    }

    internal static string ComputeNextUpIdentityHash(IReadOnlyList<ScrobNextUpShow> shows)
    {
        IEnumerable<string> canonicalRows = shows
            .OrderBy(show => show.TmdbId)
            .ThenBy(show => show.SeasonNumber)
            .ThenBy(show => show.EpisodeNumber)
            .Select(show => string.Create(
                CultureInfo.InvariantCulture,
                $"{show.TmdbId}:{show.TmdbEpisodeId}:{show.SeasonNumber}:{show.EpisodeNumber}"));
        return HashCanonicalRows(canonicalRows);
    }

    private static string HashCanonicalRows(IEnumerable<string> rows)
    {
        string canonical = string.Join('\n', rows);
        byte[] bytes = Encoding.UTF8.GetBytes(canonical);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }
}
