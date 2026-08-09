namespace Watchlist.Application;

/// <summary>
/// Contains one complete regular-season schedule from TMDB.
/// </summary>
public sealed record TmdbTvSeasonDto(
    int TmdbId,
    int SeasonNumber,
    IReadOnlyList<TmdbTvEpisodeDto> Episodes)
{
    public int TmdbId { get; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));

    public int SeasonNumber { get; } = SeasonNumber > 0
        ? SeasonNumber
        : throw new ArgumentOutOfRangeException(nameof(SeasonNumber));

    private IReadOnlyList<TmdbTvEpisodeDto> _episodes = SnapshotEpisodes(Episodes, SeasonNumber);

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
        TmdbTvEpisodeDto[] snapshot = values.ToArray();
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

        Array.Sort(
            snapshot,
            static (left, right) => left.EpisodeNumber.CompareTo(right.EpisodeNumber));
        return Array.AsReadOnly(snapshot);
    }
}
