namespace Watchlist.Application;

/// <param name="Id">Stays the same when the entry is edited.</param>
/// <param name="LoggedAt">When the entry was added, if known.</param>
public sealed record DiaryEntry(string Id, int TmdbId, DateOnly WatchedOn, DateTimeOffset? LoggedAt, bool Rewatch)
{
    public string? Title { get; init; }

    public bool Rated { get; init; }

    /// <summary>From 1 to 10, where 10 is five stars.</summary>
    public int? Rating { get; init; }
}

public interface IDiaryEntryClient
{
    /// <summary>The latest diary entries, or null when they cannot be read now.</summary>
    Task<IReadOnlyList<DiaryEntry>?> GetEntriesAsync(CancellationToken cancellationToken);
}

public interface IDiaryHistoryRepository
{
    /// <summary>IDs of entries that were already handled.</summary>
    Task<IReadOnlySet<string>> GetHandledAsync(CancellationToken cancellationToken);

    Task AddHandledAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);
}

/// <summary>Saves the latest Letterboxd diary entries to the connected Trakt account.</summary>
public sealed class DiaryHistoryService(
    IDiaryEntryClient diaryClient,
    IDiaryHistoryRepository repository,
    MovieHistoryService historyService,
    TimeProvider timeProvider)
{
    /// <summary>Used when an entry was added on another day, so the real time is unknown.</summary>
    private static readonly TimeOnly UsualTime = new(20, 0);

    /// <summary>
    /// Returns the result of every new entry, or null when the diary cannot be read. An entry is handled
    /// once, so a play that the user removes from Trakt does not come back.
    /// </summary>
    public async Task<IReadOnlyList<MoviePlayResult>?> SaveNewEntriesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DiaryEntry>? entries = await diaryClient.GetEntriesAsync(cancellationToken);
        if (entries is null)
        {
            return null;
        }

        IReadOnlySet<string> handled = await repository.GetHandledAsync(cancellationToken);
        DiaryEntry[] added = entries.Where(entry => !handled.Contains(entry.Id)).ToArray();
        IReadOnlyList<MoviePlayResult> results = await historyService.SaveAsync(
            added.Select(entry => new MoviePlay(entry.TmdbId, GetWatchedAt(entry), !entry.Rewatch)).ToArray(),
            cancellationToken);
        // Trakt may learn about a new movie later, so an unknown one is tried again.
        string[] done = added
            .Where((_, index) => results[index] != MoviePlayResult.UnknownToTrakt)
            .Select(entry => entry.Id)
            .ToArray();
        if (done.Length > 0)
        {
            await repository.AddHandledAsync(done, cancellationToken);
        }

        return results;
    }

    private DateTimeOffset GetWatchedAt(DiaryEntry entry)
    {
        TimeZoneInfo zone = timeProvider.LocalTimeZone;
        if (entry.LoggedAt is DateTimeOffset loggedAt
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(loggedAt, zone).DateTime) == entry.WatchedOn)
        {
            return loggedAt.ToUniversalTime();
        }

        DateTime local = entry.WatchedOn.ToDateTime(UsualTime);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}
