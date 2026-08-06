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
    TmdbTvExternalIdsDto ExternalIds)
{
    private IReadOnlyList<int> _regularSeasonNumbers = Array.AsReadOnly(Array.Empty<int>());

    /// <summary>
    /// Gets the unique positive regular-season numbers advertised by TMDB show details.
    /// </summary>
    public IReadOnlyList<int> RegularSeasonNumbers
    {
        get => _regularSeasonNumbers;
        init => _regularSeasonNumbers = SnapshotRegularSeasonNumbers(value);
    }

    private static IReadOnlyList<int> SnapshotRegularSeasonNumbers(IReadOnlyList<int> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        HashSet<int> uniqueNumbers = [];
        foreach (int seasonNumber in values)
        {
            if (seasonNumber <= 0 || !uniqueNumbers.Add(seasonNumber))
            {
                throw new ArgumentException(
                    "Regular season numbers must be unique and positive.",
                    nameof(RegularSeasonNumbers));
            }
        }

        int[] snapshot = uniqueNumbers.Order().ToArray();
        return Array.AsReadOnly(snapshot);
    }
}
