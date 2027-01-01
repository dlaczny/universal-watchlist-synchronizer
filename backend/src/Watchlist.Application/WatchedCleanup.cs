namespace Watchlist.Application;

/// <summary>A movie or an episode file that Radarr or Sonarr manages.</summary>
/// <param name="ManagerId">ID of the movie in Radarr or of the series in Sonarr.</param>
/// <param name="FileId">ID of the file in Radarr or Sonarr.</param>
/// <param name="SeasonNumber">Null for a movie.</param>
public sealed record StoredTitle(
    int ManagerId,
    int FileId,
    int TmdbId,
    int? SeasonNumber,
    string Title,
    long Bytes)
{
    /// <summary>Episodes in the file, usually one. Empty for a movie.</summary>
    public IReadOnlyList<int> Episodes { get; init; } = [];

    public string Key => SeasonNumber is int season
        ? $"episode:{TmdbId}:{season}:{Episodes[0]}"
        : $"movie:{TmdbId}";

    /// <summary>What the "Keep" button marks: a movie or a whole series.</summary>
    public string KeepKey => SeasonNumber is null ? $"movie:{TmdbId}" : $"series:{TmdbId}";

    /// <summary>One search in the indexers answers for every episode of a season.</summary>
    public string SearchKey => $"{KeepKey}:{SeasonNumber}";
}

/// <summary>A movie that Radarr wants to download, so it has no file.</summary>
/// <param name="AddedAt">When it was added to Radarr.</param>
public sealed record MovieWithoutFile(int ManagerId, int TmdbId, string Title, DateTimeOffset AddedAt);

public sealed record StoredTitles(long TotalBytes, long FreeBytes, IReadOnlyList<StoredTitle> Titles)
{
    public IReadOnlyList<MovieWithoutFile> MissingMovies { get; init; } = [];
}

public interface IStoredTitlesClient
{
    /// <summary>Returns null when anything cannot be read now.</summary>
    Task<StoredTitles?> GetAsync(CancellationToken cancellationToken);

    /// <summary>Whether good sources exist to download the title again, or null when that is not known now.</summary>
    Task<bool?> CanDownloadAgainAsync(StoredTitle title, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the file for good, in a way that it is not downloaded again: a movie leaves Radarr, and
    /// an episode stops being monitored in Sonarr first.
    /// </summary>
    /// <param name="onWatchlist">Whether the list import would add the movie again, so it must be excluded.</param>
    Task<bool> DeleteFilesAsync(StoredTitle title, bool onWatchlist, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the movie out of Radarr. Never deletes a file, and does nothing when the movie got one or is
    /// being downloaded.
    /// </summary>
    Task<bool> RemoveMissingAsync(MovieWithoutFile movie, CancellationToken cancellationToken);
}

/// <param name="Finished">Whether it was played to the end at any time.</param>
/// <param name="InProgress">Whether playback stopped in the middle, so not during the credits.</param>
public sealed record PlaybackItem(
    DateTimeOffset? AddedAt,
    DateTimeOffset? LastPlayedAt,
    bool Finished,
    bool InProgress)
{
    public string? Title { get; init; }

    /// <summary>Where playback stopped. Only for an item in progress.</summary>
    public PlaybackStop? Stop { get; init; }
}

public sealed record PlaybackStop(string? Title, long PositionMs, long DurationMs);

public sealed record PlaybackLibrary(
    ILookup<int, PlaybackItem> Movies,
    ILookup<LibraryEpisode, PlaybackItem> Episodes);

public interface IPlaybackClient
{
    /// <summary>Returns null when the media server cannot be read now.</summary>
    Task<PlaybackLibrary?> GetAsync(CancellationToken cancellationToken);
}

public sealed record WatchedMovie(int TmdbId, DateTimeOffset WatchedAt);

public interface IMovieDiaryClient
{
    /// <summary>The latest diary entries, or null when they cannot be read now.</summary>
    Task<IReadOnlyList<WatchedMovie>?> GetAsync(CancellationToken cancellationToken);
}

/// <param name="DueAt">When the title was watched long enough ago to be removed.</param>
/// <param name="NoticedAt">When the phone got the notice. Null until then, and the week has not started.</param>
public sealed record ScheduledRemoval(
    string Key,
    string Title,
    long Bytes,
    DateTimeOffset DueAt,
    DateTimeOffset? NoticedAt);

/// <summary>A file that the user chose to delete in the app.</summary>
public sealed record RemovalRequest(string Key, string Title, long Bytes, DateTimeOffset RequestedAt);

/// <param name="SeasonNumber">Null for a movie or a whole series.</param>
/// <param name="EpisodeNumber">Null for everything but one episode.</param>
public sealed record RemovalSelection(bool IsMovie, int TmdbId, int? SeasonNumber, int? EpisodeNumber)
{
    public bool Contains(StoredTitle title)
    {
        return title.TmdbId == TmdbId
            && title.SeasonNumber is null == IsMovie
            && (SeasonNumber is null || title.SeasonNumber == SeasonNumber)
            && (EpisodeNumber is not int episode || title.Episodes.Contains(episode));
    }
}

public sealed record RemovedTitle(string Key, string Title, long Bytes, DateTimeOffset RemovedAt);

/// <param name="Diary">Kept here because the source lists only the latest entries.</param>
/// <param name="HardToReplace">Titles without good sources, with the time of the check.</param>
public sealed record WatchedCleanupState(
    IReadOnlyList<ScheduledRemoval> Scheduled,
    IReadOnlyList<RemovedTitle> Removed,
    IReadOnlyList<WatchedMovie> Diary,
    IReadOnlyDictionary<string, DateTimeOffset> HardToReplace)
{
    public static WatchedCleanupState Empty { get; } =
        new([], [], [], new Dictionary<string, DateTimeOffset>());
}

/// <summary>Stored apart from the state, so a request is never lost while a run saves its state.</summary>
public interface IRemovalRequestRepository
{
    Task<IReadOnlyList<RemovalRequest>> GetRequestsAsync(CancellationToken cancellationToken);

    /// <summary>Adds requests, and replaces those with the same keys.</summary>
    Task AddRequestsAsync(IReadOnlyList<RemovalRequest> requests, CancellationToken cancellationToken);

    Task RemoveRequestsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken);
}

public interface IWatchedCleanupRepository
{
    Task<WatchedCleanupState> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(WatchedCleanupState state, CancellationToken cancellationToken);

    /// <summary>Titles marked with the "Keep" button.</summary>
    Task<IReadOnlySet<string>> GetKeptAsync(CancellationToken cancellationToken);

    Task SetKeptAsync(string keepKey, bool kept, CancellationToken cancellationToken);
}

public enum CleanupStatus
{
    Requested = -1,
    CanBeRemoved = 0,
    Kept = 1,
    Started = 2,
    WatchedRecently = 3,
    WatchedBeforeDownload = 4,
    OnWatchlist = 5,
    HardToReplace = 6,
    SourcesUnknown = 7
}

public sealed record CleanupCandidate(StoredTitle Title, CleanupStatus Status, DateTimeOffset? WatchedAt)
{
    public DateTimeOffset DueAt => (WatchedAt ?? DateTimeOffset.MinValue)
        + (Title.SeasonNumber is null ? WatchedCleanupRules.MovieAge : WatchedCleanupRules.EpisodeAge);
}
