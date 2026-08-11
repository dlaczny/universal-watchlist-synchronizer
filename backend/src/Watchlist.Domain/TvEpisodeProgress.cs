namespace Watchlist.Domain;

public sealed record TvEpisodeProgress(
    long? TraktEpisodeId,
    int? TvdbId,
    int SeasonNumber,
    int EpisodeNumber,
    string? Title,
    DateTimeOffset? AiredAt,
    bool Watched,
    DateTimeOffset? WatchedAt)
{
    public int? TmdbEpisodeId { get; init; }

    public static TvEpisodeProgress CreateV3(
        int tmdbEpisodeId,
        int seasonNumber,
        int episodeNumber,
        string? title,
        DateTimeOffset? airedAt,
        bool watched,
        DateTimeOffset? watchedAt)
    {
        if (tmdbEpisodeId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tmdbEpisodeId));
        }

        return new TvEpisodeProgress(
            null,
            null,
            seasonNumber,
            episodeNumber,
            title,
            airedAt,
            watched,
            watchedAt)
        {
            TmdbEpisodeId = tmdbEpisodeId
        };
    }
}
