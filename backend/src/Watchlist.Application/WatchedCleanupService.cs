using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Frees disk space by removing watched titles, a week after the phone was told. When anything it needs
/// is not known, it removes nothing.
/// </summary>
public sealed class WatchedCleanupService(
    IWatchedCleanupRepository repository,
    IStoredTitlesClient storedTitles,
    IPlaybackClient playbackClient,
    IMovieDiaryClient diaryClient,
    ITvShowReadRepository tvRepository,
    RecentlyWatchedEpisodes recent,
    TimeProvider timeProvider,
    IPhoneNotifier? notifier = null)
{
    public static readonly TimeSpan NoticePeriod = TimeSpan.FromDays(7);

    /// <summary>Each check searches every indexer, so one run makes only a few.</summary>
    public const int ChecksPerRun = 5;

    private static readonly TimeSpan HardToReplaceLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// Shows what the rules say now, whatever the disk usage is. Changes nothing. Returns null when
    /// something cannot be read.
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
        long excess = BytesOverLimit(read.Stored);
        if (excess <= 0)
        {
            // There is enough space again, so the next notice starts a new week.
            await repository.SaveAsync(state with { Scheduled = [] }, cancellationToken);
            return [];
        }

        CleanupCandidate[] removable = read.Candidates
            .Where(candidate => candidate.Status == CleanupStatus.CanBeRemoved)
            .ToArray();
        state = state with
        {
            Scheduled = state.Scheduled
                .Where(scheduled => removable.Any(candidate => candidate.Title.Key == scheduled.Key))
                .ToArray()
        };
        await repository.SaveAsync(state, cancellationToken);

        int checks = ChecksPerRun;
        List<RemovedTitle> removed = [];
        DateTimeOffset now = timeProvider.GetUtcNow();
        foreach (StoredTitle title in removable.Select(candidate => candidate.Title))
        {
            ScheduledRemoval? scheduled = state.Scheduled.FirstOrDefault(entry => entry.Key == title.Key);
            if (excess <= 0 || checks == 0)
            {
                break;
            }

            if (scheduled?.NoticedAt is not { } noticedAt || now - noticedAt < NoticePeriod)
            {
                continue;
            }

            checks--;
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

            // Saved first, and kept after a failure that may come too late: a season that is gone must
            // never look like one to download.
            RemovedTitle entry = new(title.Key, title.Title, title.Bytes, now);
            state = state with { Removed = [.. state.Removed.Where(other => other.Key != title.Key), entry] };
            await repository.SaveAsync(state, cancellationToken);
            if (await storedTitles.DeleteFilesAsync(title, cancellationToken))
            {
                removed.Add(entry);
                excess -= title.Bytes;
            }
            else
            {
                state = state with { Scheduled = [.. state.Scheduled, scheduled] };
                await repository.SaveAsync(state, cancellationToken);
            }
        }

        state = await ScheduleAsync(state, removable, excess, checks, now, cancellationToken);
        await SendNoticeAsync(state, now, cancellationToken);
        return removed;
    }

    /// <summary>Forgets the notices, so turning the cleanup on again starts with a new week.</summary>
    public async Task ClearScheduleAsync(CancellationToken cancellationToken)
    {
        WatchedCleanupState state = await repository.GetAsync(cancellationToken);
        if (state.Scheduled.Count > 0)
        {
            await repository.SaveAsync(state with { Scheduled = [] }, cancellationToken);
        }
    }

    private static long BytesOverLimit(StoredTitles stored)
    {
        return stored.TotalBytes <= 0
            ? 0
            : stored.TotalBytes - stored.FreeBytes
                - (long)(stored.TotalBytes * WatchedCleanupRules.MaximumUsedPart);
    }

    private async Task<WatchedCleanupState> ScheduleAsync(
        WatchedCleanupState state,
        IEnumerable<CleanupCandidate> removable,
        long excess,
        int checks,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        excess -= state.Scheduled.Sum(scheduled => scheduled.Bytes);
        foreach (StoredTitle title in removable.Select(candidate => candidate.Title))
        {
            if (excess <= 0 || checks == 0)
            {
                break;
            }

            if (state.Scheduled.Any(scheduled => scheduled.Key == title.Key)
                || state.Removed.Any(removed => removed.Key == title.Key && removed.RemovedAt == now)
                || state.HardToReplace.TryGetValue(title.Key, out DateTimeOffset checkedAt)
                    && now - checkedAt < HardToReplaceLifetime)
            {
                continue;
            }

            checks--;
            bool? available = await storedTitles.CanDownloadAgainAsync(title, cancellationToken);
            if (available == false)
            {
                state = RememberHardToReplace(state, title.Key, now);
            }
            else if (available == true)
            {
                state = state with
                {
                    Scheduled = [.. state.Scheduled, new ScheduledRemoval(title.Key, title.Title, title.Bytes, null)]
                };
                excess -= title.Bytes;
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
        ScheduledRemoval[] added = state.Scheduled.Where(scheduled => scheduled.NoticedAt is null).ToArray();
        int hour = timeProvider.GetLocalNow().Hour;
        if (added.Length == 0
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
                    .Select(scheduled => scheduled.NoticedAt is null ? scheduled with { NoticedAt = now } : scheduled)
                    .ToArray()
            },
            cancellationToken);
    }

    private async Task<ReadResult?> ReadAsync(WatchedCleanupState state, CancellationToken cancellationToken)
    {
        StoredTitles? stored = await storedTitles.GetAsync(cancellationToken);
        PlaybackLibrary? playback = stored is null ? null : await playbackClient.GetAsync(cancellationToken);
        PublishedTvGeneration? published = await tvRepository.GetPublishedAsync(cancellationToken);
        if (stored is null || playback is null || published is null)
        {
            return null;
        }

        WatchedMovie[] diary = (await diaryClient.GetAsync(cancellationToken) ?? [])
            .Concat(state.Diary)
            .Distinct()
            .ToArray();
        return new ReadResult(
            stored,
            diary,
            WatchedCleanupRules.Evaluate(
                stored,
                playback,
                diary,
                published.Shows.Select(recent.Apply),
                await repository.GetKeptAsync(cancellationToken),
                timeProvider.GetUtcNow()));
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
        IReadOnlyList<CleanupCandidate> Candidates);
}

public sealed record CleanupPreview(long TotalBytes, long FreeBytes, IReadOnlyList<CleanupCandidate> Candidates);
