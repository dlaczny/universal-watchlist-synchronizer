using System.Collections.ObjectModel;
using Watchlist.Domain;

namespace Watchlist.Application;

public sealed record TmdbTvEnrichmentResult(
    int? TvdbId,
    int? TmdbId,
    string? ImdbId,
    TvIdentityStatus IdentityStatus,
    string Title,
    int? Year,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    DateTimeOffset MetadataFetchedAt,
    TvProviderAvailability Availability,
    IReadOnlyDictionary<int, TvProviderAvailability> SeasonAvailability,
    IReadOnlyList<string> Errors)
{
    private IReadOnlyDictionary<int, TvProviderAvailability> _seasonAvailability =
        SnapshotAvailability(SeasonAvailability);
    private IReadOnlyList<TmdbTvSeasonDto> _seasons =
        SnapshotSeasons(Array.Empty<TmdbTvSeasonDto>());
    private IReadOnlyList<string> _errors = SnapshotErrors(Errors);

    public string? SourceStatus { get; init; }

    /// <summary>
    /// Gets the successfully acquired regular-season schedules in ascending season order.
    /// </summary>
    public IReadOnlyList<TmdbTvSeasonDto> Seasons
    {
        get => _seasons;
        init => _seasons = SnapshotSeasons(value);
    }

    /// <summary>
    /// Gets whether every required regular-season schedule was acquired and validated.
    /// </summary>
    public bool ScheduleComplete { get; init; }

    /// <summary>
    /// Gets aggregate owned-provider availability across regular seasons only.
    /// </summary>
    public TvAnyRegularSeasonAvailabilityState AnyRegularSeasonAvailability { get; init; } =
        TvAnyRegularSeasonAvailabilityState.Uncertain;

    public IReadOnlyDictionary<int, TvProviderAvailability> SeasonAvailability
    {
        get => _seasonAvailability;
        init => _seasonAvailability = SnapshotAvailability(value);
    }

    public IReadOnlyList<string> Errors
    {
        get => _errors;
        init => _errors = SnapshotErrors(value);
    }

    private static IReadOnlyDictionary<int, TvProviderAvailability> SnapshotAvailability(
        IReadOnlyDictionary<int, TvProviderAvailability> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Dictionary<int, TvProviderAvailability> snapshot = new();
        foreach (KeyValuePair<int, TvProviderAvailability> entry in values)
        {
            if (entry.Key <= 0 || entry.Value is null || !snapshot.TryAdd(entry.Key, entry.Value))
            {
                throw new ArgumentException("Season availability must use unique positive season numbers.", nameof(SeasonAvailability));
            }
        }

        return new ReadOnlyDictionary<int, TvProviderAvailability>(snapshot);
    }

    private static IReadOnlyList<TmdbTvSeasonDto> SnapshotSeasons(
        IReadOnlyList<TmdbTvSeasonDto> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        HashSet<int> tmdbIds = [];
        HashSet<int> episodeTmdbIds = [];
        HashSet<int> seasonNumbers = [];
        TmdbTvSeasonDto[] snapshot = values.ToArray();
        foreach (TmdbTvSeasonDto? season in snapshot)
        {
            if (season is null
                || season.TmdbId <= 0
                || season.SeasonNumber <= 0
                || !tmdbIds.Add(season.TmdbId)
                || !seasonNumbers.Add(season.SeasonNumber)
                || !HasConsistentEpisodes(season, episodeTmdbIds))
            {
                throw new ArgumentException(
                    "Schedules must have unique positive identities and consistent episodes.",
                    nameof(Seasons));
            }
        }

        Array.Sort(
            snapshot,
            static (left, right) => left.SeasonNumber.CompareTo(right.SeasonNumber));
        return Array.AsReadOnly(snapshot);
    }

    private static bool HasConsistentEpisodes(
        TmdbTvSeasonDto season,
        HashSet<int> episodeTmdbIds)
    {
        if (season.Episodes is null)
        {
            return false;
        }

        HashSet<int> episodeNumbers = [];
        return season.Episodes.All(episode =>
            episode is not null
            && episode.TmdbId > 0
            && episode.SeasonNumber == season.SeasonNumber
            && episode.EpisodeNumber > 0
            && episodeTmdbIds.Add(episode.TmdbId)
            && episodeNumbers.Add(episode.EpisodeNumber));
    }

    private static IReadOnlyList<string> SnapshotErrors(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        string[] snapshot = values.ToArray();
        if (snapshot.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Enrichment errors must be stable non-empty values.", nameof(Errors));
        }

        return Array.AsReadOnly(snapshot);
    }
}
