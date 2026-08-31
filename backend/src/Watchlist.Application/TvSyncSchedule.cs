using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Selects deterministic complete TV refresh work for one scheduler cycle.
/// </summary>
public static class TvSyncSchedule
{
    public static TvGenerationKind? Decide(
        TvGenerationManifest? publishedManifest,
        ScrobTvSourceFingerprint? currentFingerprint,
        DateTimeOffset now,
        TimeSpan fullSyncInterval)
    {
        if (now == default || now.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The scheduler timestamp must be UTC.", nameof(now));
        }

        if (fullSyncInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(fullSyncInterval));
        }

        if (publishedManifest is null)
        {
            return TvGenerationKind.ScheduledFull;
        }

        if (publishedManifest.PublishedAt > now)
        {
            return null;
        }

        DateTimeOffset lastScheduledFullAt = publishedManifest.LastScheduledFullAt
            ?? publishedManifest.PublishedAt;
        if (lastScheduledFullAt > now)
        {
            return null;
        }

        TimeSpan scheduledAge = now - lastScheduledFullAt;
        if (scheduledAge >= fullSyncInterval)
        {
            return TvGenerationKind.ScheduledFull;
        }

        if (currentFingerprint is null)
        {
            return null;
        }

        return currentFingerprint != publishedManifest.SourceFingerprintAfter
            ? TvGenerationKind.ActivityFull
            : null;
    }
}
