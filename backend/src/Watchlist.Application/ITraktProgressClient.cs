namespace Watchlist.Application;

/// <summary>Reads a complete Trakt watch history and the next episode of each started show.</summary>
public interface ITraktProgressClient
{
    Task<IReadOnlyList<TraktWatchedShow>> GetWatchedShowsAsync(
        string accessToken,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TraktUpNextShow>> GetUpNextAsync(
        string accessToken,
        CancellationToken cancellationToken);
}

public sealed record TraktWatchedShow(TraktShowIds Ids, IReadOnlyList<TraktWatchedEpisode> Episodes);

public sealed record TraktWatchedEpisode(int SeasonNumber, int EpisodeNumber, DateTimeOffset WatchedAt);

/// <summary>The TMDB episode ID is null when Trakt does not know it.</summary>
public sealed record TraktUpNextShow(
    TraktShowIds Ids,
    int SeasonNumber,
    int EpisodeNumber,
    int? TmdbEpisodeId);
