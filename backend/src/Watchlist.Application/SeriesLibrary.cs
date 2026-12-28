namespace Watchlist.Application;

/// <summary>Reads which episodes are in the media library.</summary>
public interface ISeriesLibraryClient
{
    Task<SeriesLibrary> GetSeriesAsync(CancellationToken cancellationToken);
}

/// <summary>Keeps a recent copy of the library. It is empty when the library was never reachable.</summary>
public interface ISeriesLibraryCache
{
    Task<SeriesLibrary> GetAsync(CancellationToken cancellationToken);
}

/// <param name="ServerId">ID that links to the library need, or null when it is not known.</param>
/// <param name="Episodes">Episodes that can be played.</param>
public sealed record SeriesLibrary(string? ServerId, IReadOnlyDictionary<LibraryEpisode, LibraryItem> Episodes)
{
    private readonly Lazy<Dictionary<int, LibraryAddedDto>> added = new(() => FindAdded(Episodes));

    public static SeriesLibrary Empty { get; } = new(null, new Dictionary<LibraryEpisode, LibraryItem>());

    /// <summary>Newest episodes of the series, or null when the library has none.</summary>
    public LibraryAddedDto? FindAdded(int seriesTmdbId)
    {
        return added.Value.GetValueOrDefault(seriesTmdbId);
    }

    private static Dictionary<int, LibraryAddedDto> FindAdded(
        IReadOnlyDictionary<LibraryEpisode, LibraryItem> episodes)
    {
        return episodes
            .Where(entry => entry.Value.AddedAt is not null)
            .GroupBy(entry => entry.Key.SeriesTmdbId)
            .ToDictionary(series => series.Key, series =>
            {
                (LibraryEpisode newest, LibraryItem item) = series
                    .OrderByDescending(entry => entry.Value.AddedAt)
                    .ThenByDescending(entry => entry.Key.SeasonNumber)
                    .ThenByDescending(entry => entry.Key.EpisodeNumber)
                    .First();
                DateTimeOffset addedAt = item.AddedAt!.Value;
                int count = series.Count(entry => entry.Key.SeasonNumber == newest.SeasonNumber
                    && entry.Value.AddedAt > addedAt.AddDays(-1));
                return new LibraryAddedDto(addedAt, newest.SeasonNumber, newest.EpisodeNumber, count);
            });
    }
}

/// <param name="WatchedAt">Time of the last complete play, or null when it was not watched.</param>
public sealed record LibraryItem(string Key, DateTimeOffset? WatchedAt = null, DateTimeOffset? AddedAt = null);

public readonly record struct LibraryEpisode(int SeriesTmdbId, int SeasonNumber, int EpisodeNumber);
