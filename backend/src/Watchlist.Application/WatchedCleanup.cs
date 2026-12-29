namespace Watchlist.Application;

/// <summary>A movie or one season whose files Radarr or Sonarr manages.</summary>
/// <param name="ManagerId">ID of the movie in Radarr or of the series in Sonarr.</param>
/// <param name="SeasonNumber">Null for a movie.</param>
/// <param name="Complete">False while episodes are missing or still to air.</param>
/// <param name="Episodes">How many episodes the season has. Zero for a movie.</param>
public sealed record StoredTitle(
    int ManagerId,
    int TmdbId,
    int? SeasonNumber,
    string Title,
    long Bytes,
    bool Complete = true,
    int Episodes = 0)
{
    public string Key => SeasonNumber is int season ? $"season:{TmdbId}:{season}" : $"movie:{TmdbId}";

    /// <summary>What the "Keep" button marks: a movie or a whole series.</summary>
    public string KeepKey => SeasonNumber is null ? $"movie:{TmdbId}" : $"series:{TmdbId}";
}

public sealed record StoredTitles(long TotalBytes, long FreeBytes, IReadOnlyList<StoredTitle> Titles);

public interface IStoredTitlesClient
{
    /// <summary>Returns null when anything cannot be read now.</summary>
    Task<StoredTitles?> GetAsync(CancellationToken cancellationToken);

    /// <summary>Whether good sources exist to download the title again, or null when that is not known now.</summary>
    Task<bool?> CanDownloadAgainAsync(StoredTitle title, CancellationToken cancellationToken);

    /// <summary>
    /// Stops monitoring the title, so it is not downloaded again, and only then deletes its files for good.
    /// </summary>
    Task<bool> DeleteFilesAsync(StoredTitle title, CancellationToken cancellationToken);
}

/// <param name="Finished">Whether it was played to the end at any time.</param>
/// <param name="InProgress">Whether playback stopped in the middle, so not during the credits.</param>
public sealed record PlaybackItem(
    DateTimeOffset? AddedAt,
    DateTimeOffset? LastPlayedAt,
    bool Finished,
    bool InProgress);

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

/// <param name="NoticedAt">When the phone got the notice. Null until then, and the week has not started.</param>
public sealed record ScheduledRemoval(string Key, string Title, long Bytes, DateTimeOffset? NoticedAt);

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
    CanBeRemoved = 0,
    Kept = 1,
    Started = 2,
    WatchedRecently = 3,
    WatchedBeforeDownload = 4,
    SeasonIncomplete = 5,
    HardToReplace = 6,
    SourcesUnknown = 7
}

public sealed record CleanupCandidate(StoredTitle Title, CleanupStatus Status, DateTimeOffset? WatchedAt);
