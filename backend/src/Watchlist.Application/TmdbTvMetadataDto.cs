namespace Watchlist.Application;

public sealed record TmdbTvMetadataDto(
    int TmdbId,
    string Name,
    string OriginalName,
    string? Overview,
    string? FirstAirDate,
    string? Status,
    string? PosterPath,
    string? BackdropPath,
    string? PosterUrl,
    string? BackdropUrl,
    IReadOnlyList<string> Genres,
    string? OriginalLanguage,
    double? TmdbVoteAverage,
    int? TmdbVoteCount,
    TmdbTvExternalIdsDto ExternalIds,
    IReadOnlyList<TmdbTvSeasonSummaryDto> RegularSeasons)
{
    private IReadOnlyList<TmdbTvSeasonSummaryDto> _regularSeasons =
        SnapshotRegularSeasons(RegularSeasons);

    /// <summary>
    /// Gets the complete regular-season summaries advertised by TMDB show details.
    /// </summary>
    public IReadOnlyList<TmdbTvSeasonSummaryDto> RegularSeasons
    {
        get => _regularSeasons;
        init => _regularSeasons = SnapshotRegularSeasons(value);
    }

    /// <summary>
    /// Gets the regular season numbers as a deterministic convenience view.
    /// </summary>
    public IReadOnlyList<int> RegularSeasonNumbers
    {
        get
        {
            int[] seasonNumbers = _regularSeasons
                .Select(season => season.SeasonNumber)
                .ToArray();
            return Array.AsReadOnly(seasonNumbers);
        }
    }

    private static IReadOnlyList<TmdbTvSeasonSummaryDto> SnapshotRegularSeasons(
        IReadOnlyList<TmdbTvSeasonSummaryDto> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        HashSet<int> uniqueTmdbIds = [];
        HashSet<int> uniqueNumbers = [];
        TmdbTvSeasonSummaryDto[] snapshot = values.ToArray();
        foreach (TmdbTvSeasonSummaryDto? season in snapshot)
        {
            if (season is null
                || season.TmdbId <= 0
                || season.SeasonNumber <= 0
                || !uniqueTmdbIds.Add(season.TmdbId)
                || !uniqueNumbers.Add(season.SeasonNumber))
            {
                throw new ArgumentException(
                    "Regular season summaries must be non-null, unique, and positive.",
                    nameof(RegularSeasons));
            }
        }

        Array.Sort(
            snapshot,
            static (left, right) => left.SeasonNumber.CompareTo(right.SeasonNumber));
        return Array.AsReadOnly(snapshot);
    }
}
