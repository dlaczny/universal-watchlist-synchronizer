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
/// <param name="Episodes">Item keys of the episodes that can be played.</param>
public sealed record SeriesLibrary(string? ServerId, IReadOnlyDictionary<LibraryEpisode, string> Episodes)
{
    public static SeriesLibrary Empty { get; } = new(null, new Dictionary<LibraryEpisode, string>());
}

public readonly record struct LibraryEpisode(int SeriesTmdbId, int SeasonNumber, int EpisodeNumber);
