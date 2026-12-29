using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Requests the season to watch now, and near its end the next one, for series that were added to
/// the watchlist after the first run. When anything it needs is not known, it waits.
/// </summary>
public sealed class SeasonAutomationService(
    ISeasonAutomationRepository repository,
    ITvShowReadRepository tvRepository,
    IStreamingServiceSelectionRepository selectionRepository,
    ISeriesLibraryCache libraryCache,
    ISeriesDownloadClient downloadClient,
    SeriesRequestService requestService,
    RecentlyWatchedEpisodes recent,
    TimeProvider timeProvider,
    IWatchedCleanupRepository? cleanupRepository = null)
{
    /// <summary>The next season starts when this many episodes or fewer are left.</summary>
    private const int EpisodesLeft = 2;

    /// <summary>Space that stays free after everything in the download queue is finished.</summary>
    public const long MinimumFreeBytes = 200_000_000_000;

    /// <summary>Space kept for a season that was just requested and is not in the queue yet.</summary>
    public const long SeasonBytes = 50_000_000_000;

    /// <summary>Lists what is due now. Changes nothing.</summary>
    public async Task<IReadOnlyList<PlannedSeason>> PlanAsync(CancellationToken cancellationToken)
    {
        SeasonAutomationState? state = await repository.GetAsync(cancellationToken);
        TvShow[] shows = await GetShowsAsync(cancellationToken);
        return state is null ? [] : await PlanAsync(FollowNew(state, shows), shows, cancellationToken);
    }

    /// <summary>Returns the seasons that were requested now.</summary>
    public async Task<IReadOnlyList<PlannedSeason>> RunAsync(CancellationToken cancellationToken)
    {
        TvShow[] shows = await GetShowsAsync(cancellationToken);
        SeasonAutomationState? saved = await repository.GetAsync(cancellationToken);
        if (saved is null && WatchlistOf(shows).Length == 0)
        {
            // An unread watchlist must not make every series look new later.
            return [];
        }

        SeasonAutomationState state = saved is null
            ? new SeasonAutomationState(WatchlistOf(shows), [])
            : FollowNew(saved, shows);
        if (saved is null || state.SeenSeries.Count != saved.SeenSeries.Count)
        {
            await repository.SaveAsync(state, cancellationToken);
        }

        List<PlannedSeason> started = [];
        foreach (PlannedSeason season in await PlanAsync(state, shows, cancellationToken))
        {
            if (season.Decision == SeasonDecision.InLibrary)
            {
                state = await RememberAsync(state, season, SeriesDownloadResult.AlreadyDownloaded, cancellationToken);
                continue;
            }

            if (season.Decision != SeasonDecision.Download)
            {
                continue;
            }

            if ((await downloadClient.GetFreeBytesAsync(cancellationToken) ?? 0)
                < MinimumFreeBytes + (started.Count + 1) * SeasonBytes)
            {
                // The rest waits for free space.
                break;
            }

            SeriesDownloadResult result = await requestService.RequestSeasonAsync(
                new SeriesDownloadRequest(season.TmdbId, season.SeasonNumber),
                cancellationToken);
            if (result is SeriesDownloadResult.NotConfigured
                or SeriesDownloadResult.Unavailable
                or SeriesDownloadResult.TooFarAhead)
            {
                continue;
            }

            started.Add(season);
            state = await RememberAsync(state, season, result, cancellationToken);
        }

        return started;
    }

    private async Task<TvShow[]> GetShowsAsync(CancellationToken cancellationToken)
    {
        PublishedTvGeneration? published = await tvRepository.GetPublishedAsync(cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        return published?.Shows.Select(show => TvNextEpisode.Complete(recent.Apply(show), now)).ToArray() ?? [];
    }

    private static int[] WatchlistOf(IEnumerable<TvShow> shows)
    {
        return shows
            .Where(show => show.TmdbId is not null && show.SourceMembership is { ScrobWatchlist: true })
            .Select(show => show.TmdbId!.Value)
            .ToArray();
    }

    private SeasonAutomationState FollowNew(SeasonAutomationState state, IEnumerable<TvShow> shows)
    {
        int[] added = WatchlistOf(shows).Except(state.SeenSeries).ToArray();
        return new SeasonAutomationState(
            [.. state.SeenSeries, .. added],
            [.. state.Followed, .. added.Select(tmdbId => new FollowedSeries(tmdbId, timeProvider.GetUtcNow(), []))]);
    }

    private async Task<IReadOnlyList<PlannedSeason>> PlanAsync(
        SeasonAutomationState state,
        TvShow[] shows,
        CancellationToken cancellationToken)
    {
        if (state.Followed.Count == 0)
        {
            return [];
        }

        SeriesLibrary library = await libraryCache.GetAsync(cancellationToken);
        if (library.Episodes.Count == 0)
        {
            // The library cannot be read, so a season could be downloaded twice.
            return [];
        }

        // Requesting a season would bring back its episodes that were removed after they were watched.
        string[] removed = cleanupRepository is null
            ? []
            : (await cleanupRepository.GetAsync(cancellationToken)).Removed.Select(title => title.Key).ToArray();
        IReadOnlyList<int>? selection = await selectionRepository.GetAsync(cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        List<PlannedSeason> plan = [];
        foreach (FollowedSeries followed in state.Followed)
        {
            // A series that was dropped or removed from the lists is left alone.
            TvShow? show = shows.FirstOrDefault(candidate => candidate.TmdbId == followed.TmdbId
                && candidate.SourceMembership is { IsPresent: true });
            if (show is not null)
            {
                plan.AddRange(SeasonsToWatch(show, now)
                    .Where(season => followed.Seasons.All(requested => requested.SeasonNumber != season.SeasonNumber)
                        && !removed.Any(key => key.StartsWith(
                            $"episode:{followed.TmdbId}:{season.SeasonNumber}:", StringComparison.Ordinal)))
                    .Select(season => new PlannedSeason(
                        followed.TmdbId,
                        show.Title,
                        season.SeasonNumber,
                        Decide(followed, show, season, library, selection, now))));
            }
        }

        return plan;
    }

    /// <summary>The season of the next episode, and the one after it when few episodes are left.</summary>
    private static IEnumerable<TvSeasonProgress> SeasonsToWatch(TvShow show, DateTimeOffset now)
    {
        if (show.NextEpisode is not { } next)
        {
            yield break;
        }

        int maxSeason = SeriesRequestService.GetMaxSeason(show);
        TvSeasonProgress[] seasons = show.Seasons
            .Where(season => season.SeasonNumber >= next.SeasonNumber
                && season.SeasonNumber > 0
                && season.SeasonNumber <= maxSeason
                && season.Episodes.Any(episode => episode.AiredAt <= now))
            .OrderBy(season => season.SeasonNumber)
            .ToArray();
        if (seasons.Length == 0 || seasons[0].SeasonNumber != next.SeasonNumber)
        {
            yield break;
        }

        yield return seasons[0];
        if (seasons.Length > 1
            && seasons[0].Episodes.Any(episode => episode.Watched)
            && Unwatched(seasons[0], now).Count() <= EpisodesLeft)
        {
            yield return seasons[1];
        }
    }

    private static IEnumerable<TvEpisodeProgress> Unwatched(TvSeasonProgress season, DateTimeOffset now)
    {
        return season.Episodes.Where(episode => !episode.Watched && episode.AiredAt <= now);
    }

    private static SeasonDecision Decide(
        FollowedSeries followed,
        TvShow show,
        TvSeasonProgress season,
        SeriesLibrary library,
        IReadOnlyList<int>? selection,
        DateTimeOffset now)
    {
        if (Unwatched(season, now).All(episode => library.Episodes.ContainsKey(
            new LibraryEpisode(followed.TmdbId, episode.SeasonNumber, episode.EpisodeNumber))))
        {
            return SeasonDecision.InLibrary;
        }

        return season.Availability.State switch
        {
            TvProviderState.ConfirmedUnavailable => SeasonDecision.Download,
            TvProviderState.Available => season.Availability.Offers.Any(offer =>
                offer.Category == TvProviderCategory.Flatrate
                && (selection is null || selection.Contains(offer.ProviderId)))
                    ? SeasonDecision.OnStreaming
                    : SeasonDecision.Download,
            // TMDB often has no entry at all for a season without offers, so the series decides.
            TvProviderState.Unknown when show.Availability.State
                is TvProviderState.ConfirmedUnavailable or TvProviderState.Unknown => SeasonDecision.Download,
            _ => SeasonDecision.AvailabilityUnknown
        };
    }

    private async Task<SeasonAutomationState> RememberAsync(
        SeasonAutomationState state,
        PlannedSeason season,
        SeriesDownloadResult result,
        CancellationToken cancellationToken)
    {
        RequestedSeason requested = new(season.SeasonNumber, timeProvider.GetUtcNow(), result);
        SeasonAutomationState changed = state with
        {
            Followed = state.Followed
                .Select(series => series.TmdbId == season.TmdbId
                    ? series with { Seasons = [.. series.Seasons, requested] }
                    : series)
                .ToArray()
        };
        await repository.SaveAsync(changed, cancellationToken);
        return changed;
    }
}
