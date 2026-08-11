namespace Watchlist.Application;

/// <summary>
/// Collects one complete Scrob TV snapshot between matching source fingerprints.
/// </summary>
public sealed class ScrobTvSourceCollector(IScrobTvClient scrobTvClient)
    : IScrobTvSourceCollector
{
    private const int HistoryPageSize = 100;

    public async Task<ScrobTvSourceSnapshot> CollectAsync(
        int listId,
        CancellationToken cancellationToken)
    {
        if (listId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(listId));
        }

        ScrobTvSourceFingerprint before = await scrobTvClient.GetFingerprintAsync(
            listId,
            cancellationToken).ConfigureAwait(false);
        if (before.ListId != listId)
        {
            throw new ScrobSourceSnapshotRejectedException();
        }

        ScrobWatchlistRead sourceWatchlist =
            await scrobTvClient.GetWatchlistAsync(
                listId,
                cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ScrobCompletedHistoryEvent> sourceHistory =
            await ReadCompleteHistoryAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ScrobNextUpShow> sourceNextUp = await scrobTvClient.GetNextUpAsync(
            cancellationToken).ConfigureAwait(false);
        ScrobTvSourceFingerprint after = await scrobTvClient.GetFingerprintAsync(
            listId,
            cancellationToken).ConfigureAwait(false);
        ScrobTvSourceFingerprint middle = ScrobTvSourceFingerprintBuilder.Build(
            sourceWatchlist,
            sourceHistory,
            sourceNextUp);

        if (after.ListId != listId || before != middle || middle != after)
        {
            throw new ScrobSourceRaceException();
        }

        ScrobWatchlistShow[] watchlist = ValidateWatchlist(sourceWatchlist.Shows);
        ScrobCompletedEpisode[] completedEpisodes = CollapseCompletedHistory(sourceHistory);
        ScrobNextUpShow[] nextUp = ValidateAndFilterNextUp(
            sourceNextUp,
            completedEpisodes);

        return new ScrobTvSourceSnapshot(
            middle,
            watchlist,
            completedEpisodes,
            nextUp);
    }

    private async Task<IReadOnlyList<ScrobCompletedHistoryEvent>> ReadCompleteHistoryAsync(
        CancellationToken cancellationToken)
    {
        ScrobHistoryPage firstPage = await scrobTvClient.GetCompletedHistoryPageAsync(
            1,
            HistoryPageSize,
            cancellationToken).ConfigureAwait(false);
        ValidatePageEnvelope(firstPage, 1, firstPage.TotalResults, firstPage.TotalPages);

        HashSet<int> sourceEventIds = [];
        List<ScrobCompletedHistoryEvent> items = [];
        AddHistoryEvents(firstPage.Items, sourceEventIds, items);
        for (int pageNumber = 2; pageNumber <= firstPage.TotalPages; pageNumber++)
        {
            ScrobHistoryPage page = await scrobTvClient.GetCompletedHistoryPageAsync(
                pageNumber,
                HistoryPageSize,
                cancellationToken).ConfigureAwait(false);
            ValidatePageEnvelope(
                page,
                pageNumber,
                firstPage.TotalResults,
                firstPage.TotalPages);
            AddHistoryEvents(page.Items, sourceEventIds, items);
        }

        if (items.Count != firstPage.TotalResults)
        {
            throw new ScrobSourceSnapshotRejectedException();
        }

        return Array.AsReadOnly(items.ToArray());
    }

    private static void AddHistoryEvents(
        IReadOnlyList<ScrobCompletedHistoryEvent> pageItems,
        HashSet<int> sourceEventIds,
        List<ScrobCompletedHistoryEvent> items)
    {
        foreach (ScrobCompletedHistoryEvent? historyEvent in pageItems)
        {
            if (historyEvent is null
                || historyEvent.SourceEventId <= 0
                || !sourceEventIds.Add(historyEvent.SourceEventId))
            {
                throw new ScrobSourceSnapshotRejectedException();
            }

            items.Add(historyEvent);
        }
    }

    private static void ValidatePageEnvelope(
        ScrobHistoryPage page,
        int expectedPage,
        int expectedTotalResults,
        int expectedTotalPages)
    {
        if (page.Page != expectedPage
            || page.PageSize != HistoryPageSize
            || page.TotalResults != expectedTotalResults
            || page.TotalPages != expectedTotalPages)
        {
            throw new ScrobSourceSnapshotRejectedException();
        }

        int calculatedTotalPages = Math.Max(
            1,
            (expectedTotalResults + HistoryPageSize - 1) / HistoryPageSize);
        if (expectedTotalPages != calculatedTotalPages)
        {
            throw new ScrobSourceSnapshotRejectedException();
        }

        long offset = (long)(expectedPage - 1) * HistoryPageSize;
        int expectedItemCount = expectedPage < expectedTotalPages
            ? HistoryPageSize
            : (int)Math.Max(0, expectedTotalResults - offset);
        if (page.Items.Count != expectedItemCount)
        {
            throw new ScrobSourceSnapshotRejectedException();
        }
    }

    private static ScrobWatchlistShow[] ValidateWatchlist(
        IReadOnlyList<ScrobWatchlistShow> sourceWatchlist)
    {
        ArgumentNullException.ThrowIfNull(sourceWatchlist);
        HashSet<int> identities = [];
        List<ScrobWatchlistShow> watchlist = [];
        foreach (ScrobWatchlistShow? show in sourceWatchlist)
        {
            if (show is null
                || show.TmdbId <= 0
                || !identities.Add(show.TmdbId))
            {
                throw new ScrobSourceSnapshotRejectedException();
            }

            watchlist.Add(show);
        }

        return watchlist
            .OrderBy(show => show.TmdbId)
            .ToArray();
    }

    private static ScrobCompletedEpisode[] CollapseCompletedHistory(
        IReadOnlyList<ScrobCompletedHistoryEvent> sourceHistory)
    {
        ArgumentNullException.ThrowIfNull(sourceHistory);
        Dictionary<(int TmdbId, int SeasonNumber, int EpisodeNumber), DateTimeOffset?>
            latestTimestamps = [];
        foreach (ScrobCompletedHistoryEvent? episode in sourceHistory)
        {
            if (episode is null
                || episode.TmdbId <= 0
                || episode.SeasonNumber < 0
                || episode.EpisodeNumber <= 0)
            {
                throw new ScrobSourceSnapshotRejectedException();
            }

            if (episode.SeasonNumber == 0)
            {
                continue;
            }

            (int TmdbId, int SeasonNumber, int EpisodeNumber) identity = (
                episode.TmdbId,
                episode.SeasonNumber,
                episode.EpisodeNumber);
            if (!latestTimestamps.TryGetValue(identity, out DateTimeOffset? existing)
                || episode.WatchedAt is DateTimeOffset candidate
                    && (existing is null || candidate > existing.Value))
            {
                latestTimestamps[identity] = episode.WatchedAt;
            }
        }

        return latestTimestamps
            .OrderBy(pair => pair.Key.TmdbId)
            .ThenBy(pair => pair.Key.SeasonNumber)
            .ThenBy(pair => pair.Key.EpisodeNumber)
            .Select(pair => new ScrobCompletedEpisode(
                pair.Key.TmdbId,
                pair.Key.SeasonNumber,
                pair.Key.EpisodeNumber,
                pair.Value))
            .ToArray();
    }

    private static ScrobNextUpShow[] ValidateAndFilterNextUp(
        IReadOnlyList<ScrobNextUpShow> sourceNextUp,
        IReadOnlyList<ScrobCompletedEpisode> completedEpisodes)
    {
        ArgumentNullException.ThrowIfNull(sourceNextUp);
        HashSet<int> completedShowIds = completedEpisodes
            .Select(episode => episode.TmdbId)
            .ToHashSet();
        HashSet<int> showIds = [];
        HashSet<int> episodeIds = [];
        List<ScrobNextUpShow> nextUp = [];
        foreach (ScrobNextUpShow? show in sourceNextUp)
        {
            if (show is null
                || show.TmdbId <= 0
                || show.TmdbEpisodeId <= 0
                || show.SeasonNumber <= 0
                || show.EpisodeNumber <= 0
                || !showIds.Add(show.TmdbId)
                || !episodeIds.Add(show.TmdbEpisodeId))
            {
                throw new ScrobSourceSnapshotRejectedException();
            }

            if (completedShowIds.Contains(show.TmdbId))
            {
                nextUp.Add(show);
            }
        }

        return nextUp
            .OrderBy(show => show.TmdbId)
            .ToArray();
    }
}
