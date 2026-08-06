namespace Watchlist.Application;

/// <summary>
/// Contains one complete regular-season schedule from TMDB.
/// </summary>
public sealed record TmdbTvSeasonDto(
    int TmdbId,
    int SeasonNumber,
    IReadOnlyList<TmdbTvEpisodeDto> Episodes)
{
    private IReadOnlyList<TmdbTvEpisodeDto> _episodes = SnapshotEpisodes(Episodes, SeasonNumber);

    public int TmdbId { get; init; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));

    public int SeasonNumber { get; init; } = SeasonNumber > 0
        ? SeasonNumber
        : throw new ArgumentOutOfRangeException(nameof(SeasonNumber));

    public IReadOnlyList<TmdbTvEpisodeDto> Episodes
    {
        get => _episodes;
        init => _episodes = SnapshotEpisodes(value, SeasonNumber);
    }

    private static IReadOnlyList<TmdbTvEpisodeDto> SnapshotEpisodes(
        IReadOnlyList<TmdbTvEpisodeDto> values,
        int seasonNumber)
    {
        ArgumentNullException.ThrowIfNull(values);
        HashSet<int> tmdbIds = [];
        HashSet<int> episodeNumbers = [];
        TmdbTvEpisodeDto[] snapshot = values
            .OrderBy(episode => episode?.EpisodeNumber)
            .ToArray();
        foreach (TmdbTvEpisodeDto? episode in snapshot)
        {
            if (episode is null
                || episode.SeasonNumber != seasonNumber
                || !tmdbIds.Add(episode.TmdbId)
                || !episodeNumbers.Add(episode.EpisodeNumber))
            {
                throw new ArgumentException(
                    "Season episodes must be non-null, unique, and match the regular season.",
                    nameof(Episodes));
            }
        }

        return Array.AsReadOnly(snapshot);
    }
}
