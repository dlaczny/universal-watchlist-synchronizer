namespace Watchlist.Application;

/// <summary>What a streaming app said about one title, as the TV saw it. Apps fill different fields.</summary>
/// <param name="Id">Made by the device, so a report that is sent twice is stored once.</param>
/// <param name="DurationSeconds">Null when the app does not say it.</param>
/// <param name="PlayedSeconds">How long the title really played in this session.</param>
public sealed record VodPlayReport(
    Guid Id,
    string App,
    string? Title,
    string? DisplayTitle,
    string? DisplaySubtitle,
    string? MediaId,
    string? Date,
    int? DurationSeconds,
    int PositionSeconds,
    int PlayedSeconds,
    DateTimeOffset WatchedAt);

public enum VodPlayStatus
{
    /// <summary>Exactly one title fits.</summary>
    Certain = 0,

    /// <summary>Several titles fit, or one fits only roughly.</summary>
    Uncertain = 1,
    Unknown = 2,

    /// <summary>The title is known, but less than 90% of it was watched.</summary>
    Unfinished = 3
}

public sealed record VodMatch(
    bool IsSeries,
    int TmdbId,
    string Title,
    int? SeasonNumber,
    int? EpisodeNumber,
    string? EpisodeTitle,
    int? RuntimeMinutes);

public sealed record VodPlay(VodPlayReport Report, VodPlayStatus Status, IReadOnlyList<VodMatch> Matches);

/// <param name="Links">Web addresses of the title in streaming services.</param>
public sealed record VodEpisode(
    int SeasonNumber,
    int EpisodeNumber,
    IReadOnlyList<string> Titles,
    int? RuntimeMinutes,
    IReadOnlyList<string> Links);

public sealed record VodShow(int TmdbId, IReadOnlyList<string> Titles, IReadOnlyList<VodEpisode> Episodes);

public sealed record VodMovie(
    int TmdbId,
    IReadOnlyList<string> Titles,
    int? RuntimeMinutes,
    IReadOnlyList<string> Links);

/// <param name="Id">ID in the catalog, for <see cref="IVodCatalog.GetShowAsync"/>.</param>
public sealed record VodShowReference(string Id, int TmdbId);

/// <summary>Reads titles of streaming services. Throws <see cref="VodCatalogUnavailableException"/>.</summary>
public interface IVodCatalog
{
    Task<IReadOnlyList<VodShow>> FindShowsAsync(string title, CancellationToken cancellationToken);

    Task<IReadOnlyList<VodMovie>> FindMoviesAsync(string title, CancellationToken cancellationToken);

    /// <summary>Series of one service, the most popular first.</summary>
    Task<IReadOnlyList<VodShowReference>> GetServiceShowsAsync(int providerId, CancellationToken cancellationToken);

    Task<VodShow?> GetShowAsync(string id, CancellationToken cancellationToken);

    /// <summary>Movies of one service, the most popular first, read page by page.</summary>
    IAsyncEnumerable<VodMovie> GetServiceMoviesAsync(int providerId, CancellationToken cancellationToken);
}

public sealed class VodCatalogUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public interface IVodPlayRepository
{
    Task<VodPlay?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task SaveAsync(VodPlay play, CancellationToken cancellationToken);

    /// <summary>The last plays, the newest first.</summary>
    Task<IReadOnlyList<VodPlay>> GetRecentAsync(int limit, CancellationToken cancellationToken);
}
