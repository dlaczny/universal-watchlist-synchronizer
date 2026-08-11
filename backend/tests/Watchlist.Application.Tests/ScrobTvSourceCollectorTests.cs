using FluentAssertions;
using Watchlist.Application;

namespace Watchlist.Application.Tests;

public sealed class ScrobTvSourceCollectorTests
{
    private const int ListId = 42;
    private static readonly DateTimeOffset FingerprintWatchedAt =
        new(2026, 8, 5, 19, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CollectAsync_ReadsEveryHistoryPageAndReturnsCoherentSnapshot()
    {
        DateTimeOffset watchedAt = new(2026, 8, 5, 20, 30, 0, TimeSpan.Zero);
        ScrobCompletedEpisode repeated = new(700, 1, 1, watchedAt);
        ScrobCompletedHistoryEvent[] firstPageItems = Enumerable
            .Range(1, 100)
            .Select(sourceEventId => HistoryEvent(sourceEventId, 700, 1, 1, watchedAt))
            .ToArray();
        StubScrobTvClient client = new(
            fingerprints: null,
            watchlist: [new ScrobWatchlistShow(700), new ScrobWatchlistShow(701)],
            historyPages:
            [
                new ScrobHistoryPage(1, 100, 101, 2, firstPageItems),
                new ScrobHistoryPage(
                    2,
                    100,
                    101,
                    2,
                    [HistoryEvent(101, 701, 2, 3, null)])
            ],
            nextUp: [new ScrobNextUpShow(700, 9001, 1, 2)]);
        ScrobTvSourceCollector collector = new(client);

        ScrobTvSourceSnapshot snapshot = await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        snapshot.Fingerprint.Should().Be(client.MiddleFingerprint);
        snapshot.Watchlist.Should().Equal(
            new ScrobWatchlistShow(700),
            new ScrobWatchlistShow(701));
        snapshot.CompletedEpisodes.Should().Equal(
            repeated,
            new ScrobCompletedEpisode(701, 2, 3, null));
        snapshot.NextUp.Should().Equal(new ScrobNextUpShow(700, 9001, 1, 2));
        client.RequestedHistoryPages.Should().Equal(1, 2);
        client.Operations.Should().Equal(
            "fingerprint",
            "watchlist",
            "history:1:100",
            "history:2:100",
            "next-up",
            "fingerprint");
    }

    [Fact]
    public async Task CollectAsync_DuplicateCompletedPlays_RetainsLatestKnownTimestamp()
    {
        DateTimeOffset earlier = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset later = new(2026, 8, 2, 10, 0, 0, TimeSpan.Zero);
        StubScrobTvClient client = OnePageClient(
            history:
            [
                HistoryEvent(3, 700, 1, 2, later),
                HistoryEvent(2, 700, 1, 2, earlier),
                HistoryEvent(1, 700, 1, 2, null)
            ]);
        ScrobTvSourceCollector collector = new(client);

        ScrobTvSourceSnapshot snapshot = await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        snapshot.CompletedEpisodes.Should().Equal(
            new ScrobCompletedEpisode(700, 1, 2, later));
    }

    [Fact]
    public void FingerprintBuilder_NonemptyHistoryWithoutNewestTimestamp_Rejects()
    {
        Action action = () => ScrobTvSourceFingerprintBuilder.Build(
            WatchlistRead([]),
            [
                HistoryEvent(1, 700, 1, 2, null),
                HistoryEvent(2, 700, 1, 2, null)
            ],
            []);

        action.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task CollectAsync_SeasonZero_IsIgnored()
    {
        StubScrobTvClient client = OnePageClient(
            history:
            [
                HistoryEvent(1, 700, 0, 1, DateTimeOffset.UtcNow),
                HistoryEvent(2, 700, 1, 1, null)
            ],
            nextUp: [new ScrobNextUpShow(700, 9001, 1, 2)]);
        ScrobTvSourceCollector collector = new(client);

        ScrobTvSourceSnapshot snapshot = await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        snapshot.CompletedEpisodes.Should().Equal(
            new ScrobCompletedEpisode(700, 1, 1, null));
        snapshot.NextUp.Should().ContainSingle();
    }

    [Fact]
    public async Task CollectAsync_UnstartedNextUpRow_IsExcludedWithoutRejectingGeneration()
    {
        StubScrobTvClient client = OnePageClient(
            history: [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)],
            nextUp:
            [
                new ScrobNextUpShow(700, 9001, 1, 2),
                new ScrobNextUpShow(701, 9002, 1, 1)
            ]);
        ScrobTvSourceCollector collector = new(client);

        ScrobTvSourceSnapshot snapshot = await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        snapshot.NextUp.Should().Equal(new ScrobNextUpShow(700, 9001, 1, 2));
        snapshot.Fingerprint.NextUpIdentityHash.Should()
            .Be(client.MiddleFingerprint.NextUpIdentityHash);
        snapshot.FilteredNextUpIdentityHash.Should().Be(
            ScrobTvSourceFingerprintBuilder.Build(
                new ScrobWatchlistRead(
                    ListId,
                    snapshot.Fingerprint.ListUpdatedAt,
                    0,
                    []),
                historyTotalCount: 0,
                newestCompletedEvent: null,
                snapshot.NextUp).NextUpIdentityHash);
        snapshot.FilteredNextUpIdentityHash.Should().NotBe(
            snapshot.Fingerprint.NextUpIdentityHash);
    }

    [Fact]
    public async Task CollectAsync_DifferentBeforeAndAfterFingerprints_ThrowsRace()
    {
        StubScrobTvClient client = new(
            fingerprints: [Fingerprint("a"), Fingerprint("b")],
            watchlist: [new ScrobWatchlistShow(700)],
            historyPages:
            [
                new ScrobHistoryPage(
                    1,
                    100,
                    1,
                    1,
                    [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)])
            ],
            nextUp: []);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        ScrobSourceRaceException exception = (await action.Should()
            .ThrowAsync<ScrobSourceRaceException>())
            .Which;
        exception.Message.Should().Be("The Scrob source changed during collection.");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public async Task CollectAsync_FingerprintForDifferentConfiguredList_RejectsSnapshot()
    {
        ScrobTvSourceFingerprint mismatched = Fingerprint("a") with { ListId = 99 };
        StubScrobTvClient client = new(
            fingerprints: [mismatched, mismatched],
            watchlist: [new ScrobWatchlistShow(700)],
            historyPages:
            [
                new ScrobHistoryPage(
                    1,
                    100,
                    1,
                    1,
                    [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)])
            ],
            nextUp: []);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceSnapshotRejectedException>();
    }

    [Fact]
    public async Task CollectAsync_HistoryTotalDriftsAfterFirstPage_RejectsSnapshot()
    {
        ScrobCompletedHistoryEvent[] firstPageItems = Enumerable
            .Range(1, 100)
            .Select(sourceEventId => HistoryEvent(
                sourceEventId,
                700,
                1,
                1,
                FingerprintWatchedAt))
            .ToArray();
        StubScrobTvClient client = new(
            fingerprints: null,
            watchlist: [new ScrobWatchlistShow(700)],
            historyPages:
            [
                new ScrobHistoryPage(1, 100, 101, 2, firstPageItems),
                new ScrobHistoryPage(
                    2,
                    100,
                    102,
                    2,
                    [
                        HistoryEvent(101, 700, 1, 2, null),
                        HistoryEvent(102, 700, 1, 3, null)
                    ])
            ],
            nextUp: []);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceSnapshotRejectedException>();
    }

    [Fact]
    public async Task CollectAsync_DuplicateSourceEventIdAcrossPages_RejectsSnapshot()
    {
        ScrobCompletedHistoryEvent[] firstPageItems = Enumerable
            .Range(1, 100)
            .Select(sourceEventId => HistoryEvent(
                sourceEventId,
                700,
                1,
                1,
                FingerprintWatchedAt))
            .ToArray();
        StubScrobTvClient client = new(
            fingerprints: null,
            watchlist: [new ScrobWatchlistShow(700), new ScrobWatchlistShow(701)],
            historyPages:
            [
                new ScrobHistoryPage(1, 100, 101, 2, firstPageItems),
                new ScrobHistoryPage(
                    2,
                    100,
                    101,
                    2,
                    [HistoryEvent(100, 701, 1, 1, null)])
            ],
            nextUp: []);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceSnapshotRejectedException>();
    }

    [Fact]
    public async Task CollectAsync_DuplicateWatchlistOrNextUpIdentity_RejectsSnapshot()
    {
        StubScrobTvClient client = new(
            fingerprints: null,
            watchlist:
            [
                new ScrobWatchlistShow(700),
                new ScrobWatchlistShow(700)
            ],
            historyPages:
            [
                new ScrobHistoryPage(
                    1,
                    100,
                    1,
                    1,
                    [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)])
            ],
            nextUp: [new ScrobNextUpShow(700, 9001, 1, 2)]);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceSnapshotRejectedException>();
    }

    [Fact]
    public async Task CollectAsync_AbaWatchlistMetadata_RejectsMiddlePayload()
    {
        ScrobWatchlistRead outerWatchlist = WatchlistRead(
            [new ScrobWatchlistShow(700)]);
        ScrobWatchlistRead middleWatchlist = outerWatchlist with
        {
            UpdatedAt = outerWatchlist.UpdatedAt.AddMinutes(1)
        };
        ScrobCompletedHistoryEvent[] history =
            [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)];
        ScrobTvSourceFingerprint outerFingerprint =
            ScrobTvSourceFingerprintBuilder.Build(outerWatchlist, history, []);
        StubScrobTvClient client = new(
            fingerprints: [outerFingerprint, outerFingerprint],
            watchlist: middleWatchlist.Shows,
            historyPages: [new ScrobHistoryPage(1, 100, 1, 1, history)],
            nextUp: [],
            watchlistRead: middleWatchlist);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceRaceException>();
    }

    [Fact]
    public async Task CollectAsync_AbaHistoryEvent_RejectsMiddlePayload()
    {
        ScrobWatchlistRead watchlist = WatchlistRead([new ScrobWatchlistShow(700)]);
        ScrobCompletedHistoryEvent[] outerHistory =
            [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)];
        ScrobCompletedHistoryEvent[] middleHistory =
            [HistoryEvent(2, 700, 1, 1, FingerprintWatchedAt)];
        ScrobTvSourceFingerprint outerFingerprint =
            ScrobTvSourceFingerprintBuilder.Build(watchlist, outerHistory, []);
        StubScrobTvClient client = new(
            fingerprints: [outerFingerprint, outerFingerprint],
            watchlist: watchlist.Shows,
            historyPages: [new ScrobHistoryPage(1, 100, 1, 1, middleHistory)],
            nextUp: [],
            watchlistRead: watchlist);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceRaceException>();
    }

    [Fact]
    public async Task CollectAsync_AbaNextUp_RejectsMiddlePayload()
    {
        ScrobWatchlistRead watchlist = WatchlistRead([new ScrobWatchlistShow(700)]);
        ScrobCompletedHistoryEvent[] history =
            [HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt)];
        ScrobNextUpShow[] outerNextUp = [new ScrobNextUpShow(700, 9001, 1, 2)];
        ScrobNextUpShow[] middleNextUp = [new ScrobNextUpShow(700, 9002, 1, 3)];
        ScrobTvSourceFingerprint outerFingerprint =
            ScrobTvSourceFingerprintBuilder.Build(watchlist, history, outerNextUp);
        StubScrobTvClient client = new(
            fingerprints: [outerFingerprint, outerFingerprint],
            watchlist: watchlist.Shows,
            historyPages: [new ScrobHistoryPage(1, 100, 1, 1, history)],
            nextUp: middleNextUp,
            watchlistRead: watchlist);
        ScrobTvSourceCollector collector = new(client);

        Func<Task> action = async () => await collector.CollectAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceRaceException>();
    }

    private static StubScrobTvClient OnePageClient(
        IReadOnlyList<ScrobCompletedHistoryEvent> history,
        IReadOnlyList<ScrobNextUpShow>? nextUp = null)
    {
        return new StubScrobTvClient(
            fingerprints: null,
            watchlist: [new ScrobWatchlistShow(700)],
            historyPages:
            [
                new ScrobHistoryPage(
                    1,
                    100,
                    history.Count,
                    1,
                    history)
            ],
            nextUp: nextUp ?? []);
    }

    private static ScrobWatchlistRead WatchlistRead(
        IReadOnlyList<ScrobWatchlistShow> shows)
    {
        return new ScrobWatchlistRead(
            ListId,
            new DateTimeOffset(2026, 8, 5, 20, 0, 0, TimeSpan.Zero),
            shows.Count,
            shows);
    }

    private static ScrobTvSourceFingerprint Fingerprint(string marker)
    {
        char character = marker.Single();
        return new ScrobTvSourceFingerprint(
            ListId,
            new DateTimeOffset(2026, 8, 5, 20, 0, 0, TimeSpan.Zero),
            1,
            new string(character, 64),
            1,
            HistoryEvent(1, 700, 1, 1, FingerprintWatchedAt),
            new string(character, 64));
    }

    private static ScrobCompletedHistoryEvent HistoryEvent(
        int sourceEventId,
        int tmdbId,
        int seasonNumber,
        int episodeNumber,
        DateTimeOffset? watchedAt)
    {
        return new ScrobCompletedHistoryEvent(
            sourceEventId,
            tmdbId,
            seasonNumber,
            episodeNumber,
            watchedAt);
    }

    private sealed class StubScrobTvClient(
        IReadOnlyList<ScrobTvSourceFingerprint>? fingerprints,
        IReadOnlyList<ScrobWatchlistShow> watchlist,
        IReadOnlyList<ScrobHistoryPage> historyPages,
        IReadOnlyList<ScrobNextUpShow> nextUp,
        ScrobWatchlistRead? watchlistRead = null)
        : IScrobTvClient
    {
        private readonly ScrobWatchlistRead _watchlistRead =
            watchlistRead ?? WatchlistRead(watchlist);

        private readonly Queue<ScrobTvSourceFingerprint> _fingerprints = new(
            fingerprints ?? MatchingFingerprints(
                watchlistRead ?? WatchlistRead(watchlist),
                historyPages,
                nextUp));

        private readonly IReadOnlyDictionary<int, ScrobHistoryPage> _historyPages =
            historyPages.ToDictionary(page => page.Page);

        public ScrobTvSourceFingerprint MiddleFingerprint =>
            ScrobTvSourceFingerprintBuilder.Build(
                _watchlistRead,
                _historyPages
                    .OrderBy(pair => pair.Key)
                    .SelectMany(pair => pair.Value.Items)
                    .ToArray(),
                nextUp);

        public List<int> RequestedHistoryPages { get; } = [];

        public List<string> Operations { get; } = [];

        public Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
            int listId,
            CancellationToken cancellationToken)
        {
            listId.Should().Be(ListId);
            Operations.Add("fingerprint");
            return Task.FromResult(_fingerprints.Dequeue());
        }

        public Task<ScrobWatchlistRead> GetWatchlistAsync(
            int listId,
            CancellationToken cancellationToken)
        {
            listId.Should().Be(ListId);
            Operations.Add("watchlist");
            return Task.FromResult(_watchlistRead);
        }

        public Task<ScrobHistoryPage> GetCompletedHistoryPageAsync(
            int page,
            int pageSize,
            CancellationToken cancellationToken)
        {
            pageSize.Should().Be(100);
            RequestedHistoryPages.Add(page);
            Operations.Add($"history:{page}:{pageSize}");
            return Task.FromResult(_historyPages[page]);
        }

        public Task<IReadOnlyList<ScrobNextUpShow>> GetNextUpAsync(
            CancellationToken cancellationToken)
        {
            Operations.Add("next-up");
            return Task.FromResult(nextUp);
        }

        private static IReadOnlyList<ScrobTvSourceFingerprint> MatchingFingerprints(
            ScrobWatchlistRead sourceWatchlist,
            IReadOnlyList<ScrobHistoryPage> sourceHistoryPages,
            IReadOnlyList<ScrobNextUpShow> sourceNextUp)
        {
            ScrobCompletedHistoryEvent[] history = sourceHistoryPages
                .OrderBy(page => page.Page)
                .SelectMany(page => page.Items)
                .ToArray();
            ScrobTvSourceFingerprint fingerprint = ScrobTvSourceFingerprintBuilder.Build(
                sourceWatchlist,
                history,
                sourceNextUp);
            return [fingerprint, fingerprint];
        }
    }
}
