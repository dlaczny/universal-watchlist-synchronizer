namespace Watchlist.Application;

/// <param name="Season">
/// Season on Trakt. Null counts through all regular seasons, for sources that number a series without seasons.
/// </param>
/// <param name="To">Null when the season was watched to its end.</param>
public sealed record PastEpisodes(int? Season, int From, int? To, DateTimeOffset WatchedAt);

/// <param name="Abandoned">
/// The series was given up, perhaps before its first episode. A series that still has unwatched episodes after the import is always abandoned.
/// </param>
public sealed record PastShow(int TmdbId, IReadOnlyList<PastEpisodes> Watched, bool Abandoned = false);

public enum ShowImportStatus
{
    Completed = 0,
    Abandoned = 1,
    AlreadySaved = 2,
    UnknownToTrakt = 3
}

/// <param name="Added">Episodes that were saved, or that would be saved by a preview.</param>
/// <param name="Missing">Episodes from the request that Trakt does not have.</param>
/// <param name="Unwatched">Aired regular episodes that stay unwatched, such as "2x1".</param>
/// <param name="Seasons">Aired episodes of each season on Trakt.</param>
/// <param name="Specials">Titles of the specials, whose numbers differ between services.</param>
public sealed record ShowImportResult(
    int TmdbId,
    string? Title,
    ShowImportStatus Status,
    int Added,
    int AlreadyWatched,
    int Missing,
    IReadOnlyList<string> Unwatched,
    IReadOnlyDictionary<int, int> Seasons,
    IReadOnlyDictionary<int, string?> Specials);

public sealed record TraktShowSchedule(
    long TraktId,
    string? Title,
    IReadOnlyList<TraktSeasonEpisode> Episodes);

public interface ITraktShowImportClient
{
    /// <summary>Every episode, specials included, or null when Trakt does not know the series.</summary>
    Task<TraktShowSchedule?> FindShowAsync(string accessToken, int tmdbId, CancellationToken cancellationToken);

    /// <summary>Trakt IDs of abandoned series. Trakt leaves them out of the series to continue.</summary>
    Task<IReadOnlySet<long>> GetDroppedShowsAsync(string accessToken, CancellationToken cancellationToken);

    Task DropShowsAsync(string accessToken, IReadOnlyCollection<long> traktIds, CancellationToken cancellationToken);
}

/// <summary>
/// Imports an old series history. A series ends up completed or abandoned, so an import never adds
/// anything to the series to continue.
/// </summary>
public sealed class ShowHistoryImportService(
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktShowImportClient importClient,
    ITraktProgressClient progressClient,
    ITraktHistoryClient historyClient,
    TimeProvider timeProvider)
{
    private const int ParallelReads = 4;

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <param name="preview">Only counts, and saves nothing.</param>
    public async Task<IReadOnlyList<ShowImportResult>> ImportAsync(
        IReadOnlyList<PastShow> shows,
        bool preview,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            ILookup<int, TraktWatchedEpisode> watched =
                (await progressClient.GetWatchedShowsAsync(accessToken, cancellationToken))
                .Where(show => show.Ids.TmdbId is not null)
                .SelectMany(show => show.Episodes.Select(episode => (show.Ids.TmdbId, Episode: episode)))
                .ToLookup(entry => entry.TmdbId!.Value, entry => entry.Episode);
            TraktShowSchedule?[] schedules = new TraktShowSchedule?[shows.Count];
            await Parallel.ForAsync(
                0,
                shows.Count,
                new ParallelOptions { MaxDegreeOfParallelism = ParallelReads, CancellationToken = cancellationToken },
                async (index, token) =>
                    schedules[index] = await importClient.FindShowAsync(accessToken, shows[index].TmdbId, token));
            Plan[] plans = shows
                .Select((show, index) => ToPlan(show, schedules[index], watched[show.TmdbId], timeProvider.GetUtcNow()))
                .ToArray();
            if (!preview)
            {
                await SaveAsync(accessToken, plans, cancellationToken);
            }

            return plans.Select(plan => plan.Result).ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task SaveAsync(string accessToken, Plan[] plans, CancellationToken cancellationToken)
    {
        long[] abandoned = plans
            .Where(plan => plan.Result.Status == ShowImportStatus.Abandoned)
            .Select(plan => plan.TraktId)
            .ToArray();
        // Series are abandoned first, so they are not among the series to continue even for a moment.
        await DropMissingAsync();
        foreach (Plan plan in plans.Where(plan => plan.Added.Count > 0))
        {
            await historyClient.AddEpisodesAsync(accessToken, plan.Added, cancellationToken);
        }

        // A new play may bring an abandoned series back.
        await DropMissingAsync();

        async Task DropMissingAsync()
        {
            IReadOnlySet<long> dropped = await importClient.GetDroppedShowsAsync(accessToken, cancellationToken);
            long[] missing = abandoned.Where(id => !dropped.Contains(id)).ToArray();
            if (missing.Length > 0)
            {
                await importClient.DropShowsAsync(accessToken, missing, cancellationToken);
            }
        }
    }

    private static Plan ToPlan(
        PastShow show,
        TraktShowSchedule? schedule,
        IEnumerable<TraktWatchedEpisode> watched,
        DateTimeOffset now)
    {
        if (schedule is null)
        {
            return new Plan(0, new Dictionary<LibraryEpisode, DateTimeOffset>(), new ShowImportResult(
                show.TmdbId, null, ShowImportStatus.UnknownToTrakt, 0, 0, 0, [], new Dictionary<int, int>(),
                new Dictionary<int, string?>()));
        }

        // Old episodes sometimes have no date. The specials are never needed to complete a series.
        TraktSeasonEpisode[] aired = schedule.Episodes
            .Where(episode => episode.FirstAired is null ? episode.SeasonNumber == 0 : episode.FirstAired <= now)
            .OrderBy(episode => episode.SeasonNumber)
            .ThenBy(episode => episode.EpisodeNumber)
            .ToArray();
        HashSet<(int, int)> known = watched
            .Select(episode => (episode.SeasonNumber, episode.EpisodeNumber))
            .ToHashSet();
        Dictionary<LibraryEpisode, DateTimeOffset> added = [];
        int alreadyWatched = 0;
        int missing = 0;
        foreach (PastEpisodes part in show.Watched)
        {
            (int Number, TraktSeasonEpisode Episode)[] candidates = part.Season is int season
                ? aired.Where(episode => episode.SeasonNumber == season)
                    .Select(episode => (episode.EpisodeNumber, episode)).ToArray()
                : aired.Where(episode => episode.SeasonNumber > 0)
                    .Select((episode, index) => (index + 1, episode)).ToArray();
            TraktSeasonEpisode[] found = candidates
                .Where(candidate => candidate.Number >= part.From && !(candidate.Number > part.To))
                .Select(candidate => candidate.Episode)
                .ToArray();
            missing += part.To is int to ? to - part.From + 1 - found.Length : found.Length == 0 ? 1 : 0;
            foreach (TraktSeasonEpisode episode in found)
            {
                if (known.Contains((episode.SeasonNumber, episode.EpisodeNumber)))
                {
                    alreadyWatched++;
                }
                else
                {
                    added.TryAdd(
                        new LibraryEpisode(show.TmdbId, episode.SeasonNumber, episode.EpisodeNumber),
                        part.WatchedAt);
                }
            }
        }

        string[] unwatched = aired
            .Where(episode => episode.SeasonNumber > 0
                && !known.Contains((episode.SeasonNumber, episode.EpisodeNumber))
                && !added.ContainsKey(new LibraryEpisode(show.TmdbId, episode.SeasonNumber, episode.EpisodeNumber)))
            .Select(episode => $"{episode.SeasonNumber}x{episode.EpisodeNumber}")
            .ToArray();
        // A series that needs no change keeps the state that the user gave it.
        ShowImportStatus status = added.Count == 0 && known.Count > 0 ? ShowImportStatus.AlreadySaved
            : show.Abandoned || unwatched.Length > 0 ? ShowImportStatus.Abandoned
            : ShowImportStatus.Completed;
        return new Plan(schedule.TraktId, added, new ShowImportResult(
            show.TmdbId,
            schedule.Title,
            status,
            added.Count,
            alreadyWatched,
            missing,
            unwatched,
            aired.GroupBy(episode => episode.SeasonNumber).ToDictionary(group => group.Key, group => group.Count()),
            aired.Where(episode => episode.SeasonNumber == 0)
                .ToDictionary(episode => episode.EpisodeNumber, episode => episode.Title)));
    }

    private sealed record Plan(
        long TraktId,
        IReadOnlyDictionary<LibraryEpisode, DateTimeOffset> Added,
        ShowImportResult Result);
}
