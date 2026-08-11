using System.Collections.ObjectModel;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Contains a complete, unpublished TV generation and its source evidence.
/// </summary>
public sealed record TvGenerationDraft(
    string GenerationId,
    TvGenerationKind Kind,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    TraktActivityCursor? ActivityBefore,
    TraktActivityCursor? ActivityAfter,
    int? WatchlistPageCount,
    int WatchlistItemCount,
    int? ProgressPageCount,
    int ProgressItemCount,
    string RequestContractVersion,
    IReadOnlyDictionary<string, string> RequestFilters,
    string MembershipHash,
    string ProgressHash,
    IReadOnlyList<TvShow> Shows,
    IReadOnlyList<TvLifecycleEvent> LifecycleEvents,
    IReadOnlyList<string> EnrichmentErrors)
{
    private IReadOnlyDictionary<string, string> _requestFilters = Snapshot(RequestFilters);
    private IReadOnlyList<TvShow> _shows = Snapshot(Shows);
    private IReadOnlyList<TvLifecycleEvent> _lifecycleEvents = Snapshot(LifecycleEvents);
    private IReadOnlyList<string> _enrichmentErrors = Snapshot(EnrichmentErrors);

    public string SchemaVersion { get; init; } = "2";

    public ScrobTvSourceFingerprint? SourceFingerprintBefore { get; init; }

    public ScrobTvSourceFingerprint? SourceFingerprintAfter { get; init; }

    public int CompletedHistoryItemCount { get; init; }

    public int NextUpItemCount { get; init; }

    /// <summary>
    /// Gets the canonical identity hash of filtered Scrob Continue Watching rows.
    /// </summary>
    public string? FilteredNextUpIdentityHash { get; init; }

    public IReadOnlyDictionary<string, string> RequestFilters
    {
        get => _requestFilters;
        init => _requestFilters = Snapshot(value);
    }

    public IReadOnlyList<TvShow> Shows
    {
        get => _shows;
        init => _shows = Snapshot(value);
    }

    public IReadOnlyList<TvLifecycleEvent> LifecycleEvents
    {
        get => _lifecycleEvents;
        init => _lifecycleEvents = Snapshot(value);
    }

    public IReadOnlyList<string> EnrichmentErrors
    {
        get => _enrichmentErrors;
        init => _enrichmentErrors = Snapshot(value);
    }

    public static TvGenerationDraft CreateV3(
        string generationId,
        TvGenerationKind kind,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        ScrobTvSourceFingerprint sourceFingerprintBefore,
        ScrobTvSourceFingerprint sourceFingerprintAfter,
        int watchlistItemCount,
        int completedHistoryItemCount,
        int nextUpItemCount,
        string filteredNextUpIdentityHash,
        IReadOnlyList<TvShow> shows,
        IReadOnlyList<TvLifecycleEvent> lifecycleEvents,
        IReadOnlyList<string> enrichmentErrors)
    {
        ArgumentNullException.ThrowIfNull(sourceFingerprintBefore);
        ArgumentNullException.ThrowIfNull(sourceFingerprintAfter);
        ArgumentException.ThrowIfNullOrWhiteSpace(filteredNextUpIdentityHash);
        ArgumentNullException.ThrowIfNull(shows);
        TvSnapshotValidator validator = new();
        return new TvGenerationDraft(
            generationId,
            kind,
            startedAt,
            completedAt,
            null,
            null,
            null,
            watchlistItemCount,
            null,
            completedHistoryItemCount,
            TvSnapshotValidator.ScrobRequestContractVersion,
            new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(StringComparer.Ordinal)),
            validator.ComputeMembershipHash(shows),
            validator.ComputeProgressHash(shows),
            shows,
            lifecycleEvents,
            enrichmentErrors)
        {
            SchemaVersion = "3",
            SourceFingerprintBefore = sourceFingerprintBefore,
            SourceFingerprintAfter = sourceFingerprintAfter,
            CompletedHistoryItemCount = completedHistoryItemCount,
            NextUpItemCount = nextUpItemCount,
            FilteredNextUpIdentityHash = filteredNextUpIdentityHash
        };
    }

    private static IReadOnlyDictionary<string, string> Snapshot(
        IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        SortedDictionary<string, string> snapshot = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> value in values)
        {
            snapshot.Add(value.Key, value.Value);
        }

        return new ReadOnlyDictionary<string, string>(snapshot);
    }

    private static IReadOnlyList<T> Snapshot<T>(IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Array.AsReadOnly(values.ToArray());
    }
}
