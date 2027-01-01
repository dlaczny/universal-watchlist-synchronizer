using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Removes watched movies and episodes, a week after the phone was told, and files that the user chose to
/// delete, a week after that. When anything it needs is not known, it removes nothing.
/// </summary>
public sealed class WatchedCleanupService(
    IWatchedCleanupRepository repository,
    IRemovalRequestRepository requestRepository,
    IStoredTitlesClient storedTitles,
    IPlaybackClient playbackClient,
    IMovieDiaryClient diaryClient,
    ITvShowReadRepository tvRepository,
    IWatchlistReadRepository watchlistRepository,
    RecentlyWatchedEpisodes recent,
    TimeProvider timeProvider,
    IPhoneNotifier? notifier = null)
{
    public static readonly TimeSpan NoticePeriod = TimeSpan.FromDays(7);

    /// <summary>Each check searches every indexer, so one run makes only a few.</summary>
    public const int ChecksPerRun = 5;

    private static readonly TimeSpan HardToReplaceLifetime = TimeSpan.FromDays(7);

    /// <summary>Episodes get old enough one by one, so the phone hears about them at most once a day.</summary>
    private static readonly TimeSpan NoticeInterval = TimeSpan.FromHours(20);

    /// <summary>
    /// Shows what the rules say now. Changes nothing. Returns null when something cannot be read.
    /// </summary>
    public async Task<CleanupPreview?> PreviewAsync(bool checkSources, CancellationToken cancellationToken)
    {
        WatchedCleanupState state = await repository.GetAsync(cancellationToken);
        if (await ReadAsync(state, cancellationToken) is not { } read)
        {
            return null;
        }

        List<CleanupCandidate> candidates = [];
        foreach (CleanupCandidate candidate in read.Candidates)
        {
            bool? available = checkSources && candidate.Status == CleanupStatus.CanBeRemoved
                ? await storedTitles.CanDownloadAgainAsync(candidate.Title, cancellationToken)
                : true;
            candidates.Add(candidate with
            {
                Status = available switch
                {
                    true => candidate.Status,
                    false => CleanupStatus.HardToReplace,
                    null => CleanupStatus.SourcesUnknown
                }
            });
        }

        return new CleanupPreview(read.Stored.TotalBytes, read.Stored.FreeBytes, candidates);
    }

    /// <summary>Returns the titles that were removed now.</summary>
    public async Task<IReadOnlyList<RemovedTitle>> RunAsync(CancellationToken cancellationToken)
    {
        WatchedCleanupState state = await repository.GetAsync(cancellationToken);
        if (await ReadAsync(state, cancellationToken) is not { } read)
        {
            return [];
        }

        state = state with { Diary = read.Diary };
        DateTimeOffset now = timeProvider.GetUtcNow();
        CleanupCandidate[] watched = read.Candidates
            .Where(candidate => candidate.Status is CleanupStatus.CanBeRemoved or CleanupStatus.WatchedRecently)
            .ToArray();
        state = state with
        {
            Scheduled = (
                from scheduled in state.Scheduled
                join candidate in watched on scheduled.Key equals candidate.Title.Key
                select scheduled with
                {
                    DueAt = candidate.DueAt,
                    // Opened again after the notice, so the notice comes again too.
                    NoticedAt = IsNoticeDue(candidate.DueAt, now) ? scheduled.NoticedAt : null
                }).ToArray()
        };
        await repository.SaveAsync(state, cancellationToken);

        // A file that is gone must not leave a request behind for one that is downloaded later.
        string[] gone = (await requestRepository.GetRequestsAsync(cancellationToken))
            .Select(request => request.Key)
            .Except(read.Stored.Titles.Select(title => title.Key))
            .ToArray();
        if (gone.Length > 0)
        {
            await requestRepository.RemoveRequestsAsync(gone, cancellationToken);
        }

        await RemoveWatchedMissingAsync(read, cancellationToken);

        HashSet<string> searches = [];
        List<RemovedTitle> removed = [];
        foreach (StoredTitle title in read.Candidates
            .Where(candidate => candidate.Status == CleanupStatus.Requested)
            .Select(candidate => candidate.Title))
        {
            // The request may have been taken back during this run.
            RemovalRequest? request = (await requestRepository.GetRequestsAsync(cancellationToken))
                .FirstOrDefault(entry => entry.Key == title.Key);
            if (request is null || now - request.RequestedAt < NoticePeriod)
            {
                continue;
            }

            bool onWatchlist = title.SeasonNumber is null && read.Watchlist.Contains(title.TmdbId);
            (state, RemovedTitle? entry) = await DeleteAsync(state, title, onWatchlist, now, cancellationToken);
            if (entry is not null)
            {
                removed.Add(entry);
                await requestRepository.RemoveRequestsAsync([title.Key], cancellationToken);
            }
        }

        foreach (StoredTitle title in watched
            .Where(candidate => candidate.Status == CleanupStatus.CanBeRemoved).Select(candidate => candidate.Title))
        {
            ScheduledRemoval? scheduled = state.Scheduled.FirstOrDefault(entry => entry.Key == title.Key);
            if (scheduled?.NoticedAt is not { } noticedAt
                || now - noticedAt < NoticePeriod
                || !TrySearch(searches, title))
            {
                continue;
            }

            bool? available = await storedTitles.CanDownloadAgainAsync(title, cancellationToken);
            if (available is null)
            {
                continue;
            }

            // The search takes a while, and the title could be kept in the meantime.
            bool kept = (await repository.GetKeptAsync(cancellationToken)).Contains(title.KeepKey);
            state = state with { Scheduled = Without(state.Scheduled, title.Key) };
            if (available == false || kept)
            {
                state = available == false ? RememberHardToReplace(state, title.Key, now) : state;
                await repository.SaveAsync(state, cancellationToken);
                continue;
            }

            (state, RemovedTitle? entry) = await DeleteAsync(state, title, false, now, cancellationToken);
            if (entry is not null)
            {
                removed.Add(entry);
            }
            else
            {
                state = state with { Scheduled = [.. state.Scheduled, scheduled] };
                await repository.SaveAsync(state, cancellationToken);
            }
        }

        state = await ScheduleAsync(state, watched, searches, now, cancellationToken);
        await SendNoticeAsync(state, now, cancellationToken);
        return removed;
    }

    /// <summary>
    /// Puts files on the shelf because the user asked for it, without any other rule. Returns them, or
    /// null when the download managers cannot be read now.
    /// </summary>
    public async Task<IReadOnlyList<RemovalRequest>?> RequestAsync(
        RemovalSelection selection,
        CancellationToken cancellationToken)
    {
        if (await storedTitles.GetAsync(cancellationToken) is not { } stored)
        {
            return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        RemovalRequest[] requests = stored.Titles
            .Where(selection.Contains)
            .Select(title => new RemovalRequest(title.Key, title.Title, title.Bytes, now))
            .ToArray();
        if (requests.Length > 0)
        {
            await requestRepository.AddRequestsAsync(requests, cancellationToken);
            if (selection.SeasonNumber is null)
            {
                await repository.SetKeptAsync(
                    $"{(selection.IsMovie ? "movie" : "series")}:{selection.TmdbId}", false, cancellationToken);
            }
        }

        return requests;
    }

    /// <summary>Marks a movie or a whole series with "Keep", which also takes back requests, or unmarks it.</summary>
    public async Task SetKeptAsync(string keepKey, bool kept, CancellationToken cancellationToken)
    {
        await repository.SetKeptAsync(keepKey, kept, cancellationToken);
        if (kept)
        {
            await requestRepository.RemoveRequestsAsync(
                (await requestRepository.GetRequestsAsync(cancellationToken))
                    .Select(request => request.Key)
                    .Where(key => ToKeepKey(key) == keepKey)
                    .ToArray(),
                cancellationToken);
        }
    }

    /// <summary>The key of an episode starts with the ID of its series.</summary>
    public static string ToKeepKey(string key)
    {
        string[] parts = key.Split(':');
        return parts[0] == "episode" ? $"series:{parts[1]}" : key;
    }

    private async Task<(WatchedCleanupState State, RemovedTitle? Removed)> DeleteAsync(
        WatchedCleanupState state,
        StoredTitle title,
        bool onWatchlist,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Saved first, and kept after a failure that may come too late: an episode that is gone must
        // never look like one to download.
        RemovedTitle entry = new(title.Key, title.Title, title.Bytes, now);
        state = state with { Removed = [.. state.Removed.Where(other => other.Key != title.Key), entry] };
        await repository.SaveAsync(state, cancellationToken);
        return (state, await storedTitles.DeleteFilesAsync(title, onWatchlist, cancellationToken) ? entry : null);
    }

    /// <summary>
    /// The list import only adds movies to Radarr, so one that was watched elsewhere before it was found
    /// would still be downloaded. A movie added after it was watched is wanted again, and stays.
    /// </summary>
    private async Task RemoveWatchedMissingAsync(ReadResult read, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> kept = await repository.GetKeptAsync(cancellationToken);
        foreach (MovieWithoutFile movie in read.Stored.MissingMovies.Where(movie =>
            !read.Watchlist.Contains(movie.TmdbId)
            && !kept.Contains($"movie:{movie.TmdbId}")
            && read.Diary.Any(entry => entry.TmdbId == movie.TmdbId && entry.WatchedAt > movie.AddedAt)))
        {
            await storedTitles.RemoveMissingAsync(movie, cancellationToken);
        }
    }

    private static bool IsNoticeDue(DateTimeOffset dueAt, DateTimeOffset now) => now >= dueAt - NoticePeriod;

    /// <summary>Forgets the notices, so turning the cleanup on again starts with a new week.</summary>
    public async Task ClearScheduleAsync(CancellationToken cancellationToken)
    {
        WatchedCleanupState state = await repository.GetAsync(cancellationToken);
        if (state.Scheduled.Count > 0)
        {
            await repository.SaveAsync(state with { Scheduled = [] }, cancellationToken);
        }
    }

    /// <summary>Whether this run may still ask the indexers about the title.</summary>
    private static bool TrySearch(HashSet<string> searches, StoredTitle title)
    {
        return searches.Contains(title.SearchKey)
            || searches.Count < ChecksPerRun && searches.Add(title.SearchKey);
    }

    private async Task<WatchedCleanupState> ScheduleAsync(
        WatchedCleanupState state,
        IEnumerable<CleanupCandidate> watched,
        HashSet<string> searches,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (CleanupCandidate candidate in watched)
        {
            StoredTitle title = candidate.Title;
            if (state.Scheduled.Any(scheduled => scheduled.Key == title.Key)
                || state.Removed.Any(removed => removed.Key == title.Key && removed.RemovedAt == now)
                || state.HardToReplace.TryGetValue(title.Key, out DateTimeOffset checkedAt)
                    && now - checkedAt < HardToReplaceLifetime
                || !TrySearch(searches, title))
            {
                continue;
            }

            bool? available = await storedTitles.CanDownloadAgainAsync(title, cancellationToken);
            if (available == false)
            {
                state = RememberHardToReplace(state, title.Key, now);
            }
            else if (available == true)
            {
                state = state with
                {
                    Scheduled =
                    [
                        .. state.Scheduled,
                        new ScheduledRemoval(title.Key, title.Title, title.Bytes, candidate.DueAt, null)
                    ]
                };
            }
        }

        await repository.SaveAsync(state, cancellationToken);
        return state;
    }

    private async Task SendNoticeAsync(
        WatchedCleanupState state,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ScheduledRemoval[] added = state.Scheduled
            .Where(scheduled => scheduled.NoticedAt is null && IsNoticeDue(scheduled.DueAt, now))
            .ToArray();
        int hour = timeProvider.GetLocalNow().Hour;
        if (added.Length == 0
            || state.Scheduled.Any(scheduled => now - scheduled.NoticedAt < NoticeInterval)
            || notifier is null
            || hour is < ReadyToWatchService.FirstHour or >= ReadyToWatchService.LastHour
            || !await notifier.SendAsync(
                "Do usunięcia za tydzień",
                string.Join('\n', added.Select(scheduled => scheduled.Title))
                    + "\nAby coś zostawić, otwórz tytuł w aplikacji i wybierz „Zachowaj”.",
                cancellationToken))
        {
            return;
        }

        await repository.SaveAsync(
            state with
            {
                Scheduled = state.Scheduled
                    .Select(scheduled => added.Contains(scheduled) ? scheduled with { NoticedAt = now } : scheduled)
                    .ToArray()
            },
            cancellationToken);
    }

    private async Task<ReadResult?> ReadAsync(WatchedCleanupState state, CancellationToken cancellationToken)
    {
        StoredTitles? stored = await storedTitles.GetAsync(cancellationToken);
        PlaybackLibrary? playback = stored is null ? null : await playbackClient.GetAsync(cancellationToken);
        PublishedTvGeneration? published = await tvRepository.GetPublishedAsync(cancellationToken);
        // Radarr would download a movie again while it is on the watchlist.
        HashSet<int> watchlist = (await watchlistRepository.GetItemsAsync(cancellationToken))
            .Select(WatchlistQueryService.GetTmdbId)
            .OfType<int>()
            .ToHashSet();
        if (stored is null || playback is null || published is null)
        {
            return null;
        }

        WatchedMovie[] diary = (await diaryClient.GetAsync(cancellationToken) ?? [])
            .Concat(state.Diary)
            .Distinct()
            .ToArray();
        HashSet<string> requested = (await requestRepository.GetRequestsAsync(cancellationToken))
            .Select(request => request.Key)
            .ToHashSet();
        ILookup<bool, StoredTitle> titles = stored.Titles.ToLookup(title => requested.Contains(title.Key));
        return new ReadResult(
            stored,
            diary,
            watchlist,
            [
                .. titles[true].Select(title => new CleanupCandidate(title, CleanupStatus.Requested, null)),
                .. WatchedCleanupRules.Evaluate(
                    stored with { Titles = titles[false].ToArray() },
                    playback,
                    diary,
                    published.Shows.Select(recent.Apply),
                    await repository.GetKeptAsync(cancellationToken),
                    watchlist,
                    timeProvider.GetUtcNow())
            ]);
    }

    private static ScheduledRemoval[] Without(IEnumerable<ScheduledRemoval> scheduled, string key)
    {
        return scheduled.Where(entry => entry.Key != key).ToArray();
    }

    private static WatchedCleanupState RememberHardToReplace(
        WatchedCleanupState state,
        string key,
        DateTimeOffset now)
    {
        return state with
        {
            HardToReplace = new Dictionary<string, DateTimeOffset>(state.HardToReplace) { [key] = now }
        };
    }

    private sealed record ReadResult(
        StoredTitles Stored,
        IReadOnlyList<WatchedMovie> Diary,
        IReadOnlySet<int> Watchlist,
        IReadOnlyList<CleanupCandidate> Candidates);
}

public sealed record CleanupPreview(long TotalBytes, long FreeBytes, IReadOnlyList<CleanupCandidate> Candidates);
