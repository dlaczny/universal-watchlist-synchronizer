using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>Tells the phone once about each movie or whole season that finished downloading.</summary>
public sealed class ReadyToWatchService(
    IReadyToWatchRepository repository,
    ICompletedDownloadsClient downloads,
    ITvShowReadRepository tvRepository,
    IPhoneNotifier notifier,
    TimeProvider timeProvider)
{
    /// <summary>Downloads often finish at night, so the phone stays quiet until the morning.</summary>
    public const int FirstHour = 8;

    public const int LastHour = 23;

    /// <summary>Returns the number of titles announced now.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<CompletedDownload>? completed = await downloads.GetAsync(cancellationToken);
        if (completed is null)
        {
            return 0;
        }

        ReadyTitle[] titles = await LeaveOutRunningSeasonsAsync(completed, cancellationToken);
        ReadyToWatchState? saved = await repository.GetAsync(cancellationToken);
        if (saved is null)
        {
            // What is already there is not news.
            await repository.SaveAsync(
                new ReadyToWatchState(titles.Select(title => title.Key).ToArray(), []),
                cancellationToken);
            return 0;
        }

        HashSet<string> known = saved.Known.ToHashSet();
        ReadyTitle[] added = titles.Where(title => known.Add(title.Key)).ToArray();
        ReadyToWatchState state = new(
            [.. saved.Known, .. added.Select(title => title.Key)],
            [.. saved.Waiting, .. added]);
        if (added.Length > 0)
        {
            await repository.SaveAsync(state, cancellationToken);
        }

        int hour = timeProvider.GetLocalNow().Hour;
        if (state.Waiting.Count == 0 || hour < FirstHour || hour >= LastHour
            || !await notifier.SendAsync(
                "Gotowe do obejrzenia",
                string.Join('\n', state.Waiting.Select(title => title.Title)),
                cancellationToken))
        {
            return 0;
        }

        await repository.SaveAsync(state with { Waiting = [] }, cancellationToken);
        return state.Waiting.Count;
    }

    private async Task<ReadyTitle[]> LeaveOutRunningSeasonsAsync(
        IReadOnlyList<CompletedDownload> completed,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        PublishedTvGeneration? published = await tvRepository.GetPublishedAsync(cancellationToken);
        HashSet<(int, int)> running = (published?.Shows ?? [])
            .Where(show => show.TmdbId is not null)
            .SelectMany(show => show.Seasons
                .Where(season => season.Episodes.Any(episode => episode.AiredAt > now))
                .Select(season => (show.TmdbId!.Value, season.SeasonNumber)))
            .ToHashSet();
        return completed
            .Where(download => download.SeasonNumber is not { } season || !running.Contains((download.TmdbId, season)))
            .Select(download => download.SeasonNumber is { } season
                ? new ReadyTitle($"season:{download.TmdbId}:{season}", $"{download.Title}, sezon {season}")
                : new ReadyTitle($"movie:{download.TmdbId}", download.Title))
            .DistinctBy(title => title.Key)
            .ToArray();
    }
}
