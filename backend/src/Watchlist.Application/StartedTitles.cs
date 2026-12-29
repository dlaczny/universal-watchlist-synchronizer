namespace Watchlist.Application;

/// <summary>A movie or an episode that was stopped in the middle.</summary>
public sealed record StartedTitle(
    string MediaType,
    int TmdbId,
    int? SeasonNumber,
    int? EpisodeNumber,
    string? EpisodeTitle,
    DateTimeOffset LastPlayedAt,
    long PositionMs,
    long DurationMs);

public static class StartedTitles
{
    public const int Limit = 10;

    /// <summary>Titles that nobody returned to for this long are left out, as in Plex.</summary>
    private static readonly TimeSpan Forgotten = TimeSpan.FromDays(16 * 7);

    /// <summary>The titles to finish, the one played last first, with at most one episode of a series.</summary>
    public static IReadOnlyList<StartedTitle> Choose(PlaybackLibrary library, DateTimeOffset now)
    {
        IEnumerable<StartedTitle?> movies = library.Movies.Select(copies =>
            ToTitle("movie", copies.Key, null, Last(copies, item => item)));
        // An episode that was left for a later one is not worth returning to.
        IEnumerable<StartedTitle?> episodes = library.Episodes
            .SelectMany(copies => copies.Select(item => (Episode: copies.Key, Item: item)))
            .GroupBy(entry => entry.Episode.SeriesTmdbId)
            .Select(series => Last(series, entry => entry.Item))
            .Select(entry => ToTitle("tv", entry.Episode.SeriesTmdbId, entry.Episode, entry.Item));

        return movies.Concat(episodes)
            .OfType<StartedTitle>()
            .Where(title => title.LastPlayedAt > now - Forgotten)
            .OrderByDescending(title => title.LastPlayedAt)
            .Take(Limit)
            .ToList();
    }

    private static T? Last<T>(IEnumerable<T> played, Func<T, PlaybackItem> item)
    {
        return played.Where(entry => item(entry).LastPlayedAt is not null)
            .OrderByDescending(entry => item(entry).LastPlayedAt)
            .FirstOrDefault();
    }

    private static StartedTitle? ToTitle(string mediaType, int tmdbId, LibraryEpisode? episode, PlaybackItem? item)
    {
        return item is { InProgress: true, Stop: { } stop, LastPlayedAt: { } playedAt }
            ? new StartedTitle(
                mediaType,
                tmdbId,
                episode?.SeasonNumber,
                episode?.EpisodeNumber,
                episode is null ? null : stop.Title,
                playedAt,
                stop.PositionMs,
                stop.DurationMs)
            : null;
    }
}
