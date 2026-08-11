using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class TvSchemaV3SyncServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SyncAsync_UnchangedActivityFingerprint_PublishesV3Once()
    {
        ScrobTvSourceFingerprint fingerprint = Fingerprint();
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            fingerprint,
            [new ScrobWatchlistShow(123)],
            [],
            []));
        FakeEnrichmentService enrichment = new(CreateEnrichment(scheduleComplete: true));
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            enrichment,
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        TvSyncResultDto first = await service.SyncAsync(
            TvGenerationKind.ActivityFull,
            CancellationToken.None);
        TvSyncResultDto second = await service.SyncAsync(
            TvGenerationKind.ActivityFull,
            CancellationToken.None);

        repository.Operations.Should().Equal("stage", "publish");
        repository.Staged.Should().NotBeNull();
        repository.Staged!.SchemaVersion.Should().Be("3");
        repository.Staged.Shows.Should().ContainSingle().Which.TmdbId.Should().Be(123);
        repository.Published.Should().NotBeNull();
        repository.Published!.Manifest.SchemaVersion.Should().Be("3");
        first.GenerationId.Should().Be(repository.Published.Manifest.GenerationId);
        second.GenerationId.Should().Be(first.GenerationId);
        collector.CallCount.Should().Be(2);
        enrichment.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task SyncAsync_UnchangedScheduledFingerprint_RefreshesTmdbAndPublishesFullGeneration()
    {
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            Fingerprint(),
            [new ScrobWatchlistShow(123)],
            [],
            []));
        FakeEnrichmentService enrichment = new(CreateEnrichment(scheduleComplete: true));
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            enrichment,
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);
        string firstGenerationId = repository.Published!.Manifest.GenerationId;
        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        repository.Operations.Should().Equal("stage", "publish", "stage", "publish");
        enrichment.CallCount.Should().Be(2);
        repository.Published!.Manifest.GenerationId.Should().NotBe(firstGenerationId);
        repository.Published.Manifest.LastScheduledFullAt.Should()
            .Be(repository.Published.Manifest.PublishedAt);
    }

    [Fact]
    public async Task SyncAsync_IncompleteTmdbSchedule_DoesNotStageOrPublish()
    {
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            new FakeCollector(new ScrobTvSourceSnapshot(
                Fingerprint(),
                [new ScrobWatchlistShow(123)],
                [],
                [])),
            listId: 42,
            new FakeEnrichmentService(CreateEnrichment(scheduleComplete: false)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        Func<Task> act = () => service.SyncAsync(
            TvGenerationKind.ScheduledFull,
            CancellationToken.None);

        await act.Should().ThrowAsync<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_schedule_incomplete");
        repository.Operations.Should().BeEmpty();
        repository.Published.Should().BeNull();
    }

    [Fact]
    public async Task SyncAsync_NextUpEpisodeWithUnknownTmdbAirDate_DoesNotStageOrPublish()
    {
        ScrobNextUpShow nextUp = new(123, 12_301, 1, 1);
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            0,
            ComputeWatchlistHash(),
            0,
            null,
            ComputeNextUpHash(nextUp));
        TmdbTvEnrichmentResult enrichment = CreateEnrichment(123, 1) with
        {
            Seasons =
            [
                new TmdbTvSeasonDto(
                    1231,
                    1,
                    [new TmdbTvEpisodeDto(12_301, 1, 1, null, null)])
            ]
        };
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            new FakeCollector(new ScrobTvSourceSnapshot(
                fingerprint,
                [],
                [],
                [nextUp])),
            listId: 42,
            new FakeEnrichmentService(enrichment),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        Func<Task> act = () => service.SyncAsync(
            TvGenerationKind.ScheduledFull,
            CancellationToken.None);

        await act.Should().ThrowAsync<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_next_up_schedule_mismatch");
        repository.Operations.Should().BeEmpty();
        repository.Published.Should().BeNull();
    }

    [Fact]
    public async Task SyncAsync_ConfirmedUnavailableWithOwnedRentAndBuy_PublishesV3()
    {
        TvProviderAvailability transactional = new(
            TvProviderState.ConfirmedUnavailable,
            "PL",
            Now.AddMinutes(-1),
            "https://www.themoviedb.org/tv/123/watch",
            [
                new TvProviderOffer(119, "Owned rent", TvProviderCategory.Rent, null),
                new TvProviderOffer(119, "Owned buy", TvProviderCategory.Buy, null)
            ]);
        TmdbTvEnrichmentResult enrichment = CreateEnrichment(scheduleComplete: true) with
        {
            Availability = transactional,
            SeasonAvailability = new Dictionary<int, TvProviderAvailability>
            {
                [1] = transactional
            }
        };
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            new FakeCollector(new ScrobTvSourceSnapshot(
                Fingerprint(),
                [new ScrobWatchlistShow(123)],
                [],
                [])),
            listId: 42,
            new FakeEnrichmentService(enrichment),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        TvShow published = repository.Published!.Shows.Should().ContainSingle().Subject;
        published.Availability.Should().Be(transactional);
        published.Seasons.Should().ContainSingle().Which.Availability.Should()
            .Be(transactional);
    }

    [Fact]
    public async Task SyncAsync_PublicationFailure_PreservesPriorPublishedPointer()
    {
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            Fingerprint(),
            [new ScrobWatchlistShow(123)],
            [],
            []));
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            new FakeEnrichmentService(CreateEnrichment(scheduleComplete: true)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));
        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);
        PublishedTvGeneration prior = repository.Published!;
        collector.Snapshot = collector.Snapshot with
        {
            Fingerprint = collector.Snapshot.Fingerprint with
            {
                ListUpdatedAt = Now.AddMinutes(-4)
            }
        };
        repository.FailPublication = true;

        Func<Task> act = () => service.SyncAsync(
            TvGenerationKind.ScheduledFull,
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("publication_failed");
        repository.Published.Should().BeSameAs(prior);
    }

    [Fact]
    public async Task SyncAsync_RealCollectorWithRawUnstartedNextUp_PublishesOnlyFilteredMember()
    {
        ScrobWatchlistRead watchlist = new(42, Now.AddMinutes(-5), 0, []);
        ScrobCompletedHistoryEvent completed = new(
            1,
            700,
            1,
            1,
            Now.AddDays(-1));
        ScrobNextUpShow started = new(700, 70_002, 1, 2);
        ScrobNextUpShow unstarted = new(701, 70_101, 1, 1);
        CoherentScrobClient client = new(
            watchlist,
            new ScrobHistoryPage(1, 100, 1, 1, [completed]),
            [started, unstarted]);
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            new ScrobTvSourceCollector(client),
            listId: 42,
            new PerShowEnrichmentService(tmdbId => CreateEnrichment(tmdbId, 2)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        TvGenerationDraft staged = repository.Staged!;
        staged.SourceFingerprintAfter!.NextUpIdentityHash.Should()
            .Be(ComputeNextUpHash(started, unstarted));
        staged.NextUpItemCount.Should().Be(1);
        staged.FilteredNextUpIdentityHash.Should().Be(ComputeNextUpHash(started));
        staged.FilteredNextUpIdentityHash.Should().NotBe(
            staged.SourceFingerprintAfter.NextUpIdentityHash);
        TvShow show = staged.Shows.Should().ContainSingle().Subject;
        show.TmdbId.Should().Be(700);
        show.SourceMembership.Should().Be(new TvSourceMembership(false, true));
        show.NextEpisode!.TmdbEpisodeId.Should().Be(70_002);
        repository.Published.Should().NotBeNull();
        repository.Published!.Manifest.FilteredNextUpIdentityHash.Should()
            .Be(staged.FilteredNextUpIdentityHash);
    }

    [Fact]
    public async Task SyncAsync_BuildsWatchlistNextUpHistoryAndPriorUnionWithExactEpisodeProgress()
    {
        TvGenerationDraft priorDraft = TvMongoGenerationTestData.CreateV3Draft(
            "generation-prior",
            404,
            "Prior Show",
            Now.AddDays(-1));
        PublishedTvGeneration prior = new(
            TvMongoGenerationTestData.CreateManifest(priorDraft),
            priorDraft.Shows);
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            1,
            ComputeWatchlistHash(101),
            2,
            new ScrobCompletedHistoryEvent(2, 303, 1, 1, Now.AddHours(-1)),
            ComputeNextUpHash(new ScrobNextUpShow(202, 20_202, 1, 2)));
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            fingerprint,
            [new ScrobWatchlistShow(101)],
            [
                new ScrobCompletedEpisode(202, 1, 1, Now.AddDays(-2)),
                new ScrobCompletedEpisode(303, 1, 1, Now.AddHours(-1))
            ],
            [new ScrobNextUpShow(202, 20_202, 1, 2)]));
        FakeRepository repository = new(prior);
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            new PerShowEnrichmentService(tmdbId => CreateEnrichment(
                tmdbId,
                episodeCount: tmdbId == 202 ? 2 : 1)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        TvGenerationDraft staged = repository.Staged!;
        staged.Shows.Select(show => show.TmdbId).Should().Equal(101, 202, 303, 404);
        staged.WatchlistItemCount.Should().Be(1);
        staged.CompletedHistoryItemCount.Should().Be(2);
        staged.NextUpItemCount.Should().Be(1);
        staged.Shows.Single(show => show.TmdbId == 101).SourceMembership.Should()
            .Be(new TvSourceMembership(true, false));
        TvShow nextUp = staged.Shows.Single(show => show.TmdbId == 202);
        nextUp.SourceMembership.Should().Be(new TvSourceMembership(false, true));
        nextUp.LastWatchedEpisode!.TmdbEpisodeId.Should().Be(20_201);
        nextUp.LastWatchedEpisode.WatchedAt.Should().Be(Now.AddDays(-2));
        nextUp.NextEpisode!.TmdbEpisodeId.Should().Be(20_202);
        staged.Shows.Single(show => show.TmdbId == 303).CompletedEpisodes.Should().Be(1);
        staged.Shows.Single(show => show.TmdbId == 404).SourceMembership!.IsPresent
            .Should().BeFalse();
    }

    [Fact]
    public async Task SyncAsync_RetainedV2RowWithoutTmdbIdentity_DoesNotBlockV3Candidate()
    {
        TvGenerationDraft priorDraft = TvMongoGenerationTestData.CreateDraft(
            "generation-v2-no-tmdb",
            505,
            "Legacy Without TMDB",
            Now.AddDays(-1));
        TvShow priorShow = priorDraft.Shows[0] with { TmdbId = null };
        TvSnapshotValidator validator = new();
        priorDraft = priorDraft with
        {
            Shows = [priorShow],
            MembershipHash = validator.ComputeMembershipHash([priorShow]),
            ProgressHash = validator.ComputeProgressHash([priorShow])
        };
        PublishedTvGeneration prior = new(
            TvMongoGenerationTestData.CreateManifest(priorDraft),
            priorDraft.Shows);
        FakeRepository repository = new(prior);
        TvSyncService service = TvSyncService.CreateScrob(
            new FakeCollector(new ScrobTvSourceSnapshot(
                Fingerprint(),
                [new ScrobWatchlistShow(123)],
                [],
                [])),
            listId: 42,
            new FakeEnrichmentService(CreateEnrichment(scheduleComplete: true)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        repository.Staged!.Shows.Should().ContainSingle().Which.TmdbId.Should().Be(123);
        repository.Published!.Manifest.PreviousGenerationId.Should()
            .Be(prior.Manifest.GenerationId);
    }

    [Fact]
    public async Task SyncAsync_PriorShowAbsentFromCurrentSource_PreservesWatchedProgress()
    {
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            new ScrobTvSourceFingerprint(
                42,
                Now.AddMinutes(-5),
                1,
                ComputeWatchlistHash(123),
                1,
                new ScrobCompletedHistoryEvent(1, 123, 1, 1, Now.AddDays(-1)),
                ComputeNextUpHash()),
            [new ScrobWatchlistShow(123)],
            [new ScrobCompletedEpisode(123, 1, 1, Now.AddDays(-1))],
            []));
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            new FakeEnrichmentService(CreateEnrichment(scheduleComplete: true)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));
        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);
        collector.Snapshot = new ScrobTvSourceSnapshot(
            new ScrobTvSourceFingerprint(
                42,
                Now.AddMinutes(-4),
                0,
                ComputeWatchlistHash(),
                0,
                null,
                ComputeNextUpHash()),
            [],
            [],
            []);

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        TvShow retained = repository.Staged!.Shows.Should().ContainSingle().Subject;
        retained.SourceMembership!.IsPresent.Should().BeFalse();
        retained.MissingScheduledConfirmations.Should().Be(1);
        retained.CompletedEpisodes.Should().Be(1);
        retained.LastWatchedEpisode!.Watched.Should().BeTrue();
        retained.LastWatchedEpisode.WatchedAt.Should().Be(Now.AddDays(-1));
    }

    [Fact]
    public async Task SyncAsync_SecondScheduledAbsenceWithScheduleGrowth_PublishesSourceRemoved()
    {
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            Fingerprint(),
            [new ScrobWatchlistShow(123)],
            [],
            []));
        int enrichmentCall = 0;
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            new PerShowEnrichmentService(tmdbId => CreateEnrichment(
                tmdbId,
                ++enrichmentCall == 3 ? 2 : 1)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));
        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);
        collector.Snapshot = new ScrobTvSourceSnapshot(
            new ScrobTvSourceFingerprint(
                42,
                Now.AddMinutes(-4),
                0,
                ComputeWatchlistHash(),
                0,
                null,
                ComputeNextUpHash()),
            [],
            [],
            []);
        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);
        collector.Snapshot = collector.Snapshot with
        {
            Fingerprint = collector.Snapshot.Fingerprint with
            {
                ListUpdatedAt = Now.AddMinutes(-3)
            }
        };

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        TvShow removed = repository.Published!.Shows.Should().ContainSingle().Subject;
        removed.LifecycleState.Should().Be(TvLifecycleState.SourceRemoved);
        removed.AiredEpisodes.Should().Be(2);
        removed.MissingScheduledConfirmations.Should().Be(2);
        repository.Staged!.LifecycleEvents.Should().ContainSingle()
            .Which.EventType.Should().Be("source_removed");
    }

    [Fact]
    public async Task SyncAsync_PriorShowStillInWatchlistAndNextUp_MergesOlderProgress()
    {
        FakeCollector collector = new(new ScrobTvSourceSnapshot(
            new ScrobTvSourceFingerprint(
                42,
                Now.AddMinutes(-5),
                1,
                ComputeWatchlistHash(123),
                2,
                new ScrobCompletedHistoryEvent(2, 123, 1, 2, Now.AddDays(-5)),
                ComputeNextUpHash()),
            [new ScrobWatchlistShow(123)],
            [
                new ScrobCompletedEpisode(123, 1, 1, Now.AddDays(-10)),
                new ScrobCompletedEpisode(123, 1, 2, Now.AddDays(-5))
            ],
            []));
        FakeRepository repository = new();
        TvSyncService service = TvSyncService.CreateScrob(
            collector,
            listId: 42,
            new PerShowEnrichmentService(tmdbId => CreateEnrichment(tmdbId, 3)),
            repository,
            new FakeRetentionService(),
            new TraktOperationCoordinator(),
            new FixedTimeProvider(Now));
        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);
        collector.Snapshot = new ScrobTvSourceSnapshot(
            new ScrobTvSourceFingerprint(
                42,
                Now.AddMinutes(-4),
                1,
                ComputeWatchlistHash(123),
                1,
                new ScrobCompletedHistoryEvent(3, 123, 1, 2, Now.AddHours(-1)),
                ComputeNextUpHash(new ScrobNextUpShow(123, 12_303, 1, 3))),
            [new ScrobWatchlistShow(123)],
            [new ScrobCompletedEpisode(123, 1, 2, Now.AddHours(-1))],
            [new ScrobNextUpShow(123, 12_303, 1, 3)]);

        await service.SyncAsync(TvGenerationKind.ScheduledFull, CancellationToken.None);

        TvShow show = repository.Staged!.Shows.Should().ContainSingle().Subject;
        show.SourceMembership.Should().Be(new TvSourceMembership(true, true));
        show.CompletedEpisodes.Should().Be(2);
        TvEpisodeProgress[] watched = show.Seasons.SelectMany(season => season.Episodes)
            .Where(episode => episode.Watched)
            .ToArray();
        watched.Select(episode => episode.EpisodeNumber).Should().Equal(1, 2);
        watched[0].WatchedAt.Should().Be(Now.AddDays(-10));
        watched[1].WatchedAt.Should().Be(Now.AddHours(-1));
        show.NextEpisode!.TmdbEpisodeId.Should().Be(12_303);
    }

    private static ScrobTvSourceFingerprint Fingerprint() => new(
        42,
        Now.AddMinutes(-5),
        1,
        ComputeWatchlistHash(123),
        0,
        null,
        ComputeNextUpHash());

    private static string ComputeWatchlistHash(params int[] tmdbIds)
    {
        return ScrobTvSourceFingerprintBuilder.Build(
            new ScrobWatchlistRead(
                42,
                Now,
                tmdbIds.Length,
                tmdbIds.Select(tmdbId => new ScrobWatchlistShow(tmdbId)).ToArray()),
            historyTotalCount: 0,
            newestCompletedEvent: null,
            nextUp: []).ListMembershipHash;
    }

    private static string ComputeNextUpHash(params ScrobNextUpShow[] nextUp)
    {
        return ScrobTvSourceFingerprintBuilder.Build(
            new ScrobWatchlistRead(42, Now, 0, []),
            historyTotalCount: 0,
            newestCompletedEvent: null,
            nextUp).NextUpIdentityHash;
    }

    private static TmdbTvEnrichmentResult CreateEnrichment(bool scheduleComplete)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        return new TmdbTvEnrichmentResult(
            789,
            123,
            "tt1234567",
            TvIdentityStatus.Verified,
            "Synthetic",
            2026,
            null,
            null,
            null,
            Now,
            availability,
            new Dictionary<int, TvProviderAvailability> { [1] = availability },
            [])
        {
            SourceStatus = "returning_series",
            Seasons =
            [
                new TmdbTvSeasonDto(
                    1001,
                    1,
                    [new TmdbTvEpisodeDto(2001, 1, 1, null, new DateOnly(2026, 1, 1))])
            ],
            ScheduleComplete = scheduleComplete
        };
    }

    private static TmdbTvEnrichmentResult CreateEnrichment(int tmdbId, int episodeCount)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        return new TmdbTvEnrichmentResult(
            checked(tmdbId + 100_000),
            tmdbId,
            $"tt{tmdbId:0000000}",
            TvIdentityStatus.Verified,
            $"Show {tmdbId}",
            2026,
            null,
            null,
            null,
            Now,
            availability,
            new Dictionary<int, TvProviderAvailability> { [1] = availability },
            [])
        {
            SourceStatus = "returning_series",
            Seasons =
            [
                new TmdbTvSeasonDto(
                    checked(tmdbId * 10 + 1),
                    1,
                    Enumerable.Range(1, episodeCount)
                        .Select(episodeNumber => new TmdbTvEpisodeDto(
                            checked(tmdbId * 100 + episodeNumber),
                            1,
                            episodeNumber,
                            null,
                            new DateOnly(2026, 1, episodeNumber)))
                        .ToArray())
            ],
            ScheduleComplete = true
        };
    }

    private sealed class FakeCollector(ScrobTvSourceSnapshot snapshot)
        : IScrobTvSourceCollector
    {
        public int CallCount { get; private set; }

        public ScrobTvSourceSnapshot Snapshot { get; set; } = snapshot;

        public Task<ScrobTvSourceSnapshot> CollectAsync(
            int listId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(Snapshot);
        }
    }

    private sealed class CoherentScrobClient(
        ScrobWatchlistRead watchlist,
        ScrobHistoryPage history,
        IReadOnlyList<ScrobNextUpShow> nextUp) : IScrobTvClient
    {
        private readonly ScrobTvSourceFingerprint _fingerprint =
            ScrobTvSourceFingerprintBuilder.Build(watchlist, history.Items, nextUp);

        public Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
            int listId,
            CancellationToken cancellationToken) => Task.FromResult(_fingerprint);

        public Task<ScrobWatchlistRead> GetWatchlistAsync(
            int listId,
            CancellationToken cancellationToken) => Task.FromResult(watchlist);

        public Task<ScrobHistoryPage> GetCompletedHistoryPageAsync(
            int page,
            int pageSize,
            CancellationToken cancellationToken) => Task.FromResult(history);

        public Task<IReadOnlyList<ScrobNextUpShow>> GetNextUpAsync(
            CancellationToken cancellationToken) => Task.FromResult(nextUp);
    }

    private sealed class FakeEnrichmentService(TmdbTvEnrichmentResult result)
        : ITmdbTvEnrichmentService
    {
        public int CallCount { get; private set; }

        public Task<TmdbTvEnrichmentResult> EnrichV3Async(
            int tmdbId,
            TvShow? previous,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(result);
        }

        public Task<TmdbTvEnrichmentResult> EnrichAsync(
            TraktShowMetadata current,
            IReadOnlyList<int> numberedSeasonNumbers,
            TvShow? previous,
            DateTimeOffset now,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class PerShowEnrichmentService(
        Func<int, TmdbTvEnrichmentResult> factory) : ITmdbTvEnrichmentService
    {
        public Task<TmdbTvEnrichmentResult> EnrichV3Async(
            int tmdbId,
            TvShow? previous,
            DateTimeOffset now,
            CancellationToken cancellationToken) => Task.FromResult(factory(tmdbId));

        public Task<TmdbTvEnrichmentResult> EnrichAsync(
            TraktShowMetadata current,
            IReadOnlyList<int> numberedSeasonNumbers,
            TvShow? previous,
            DateTimeOffset now,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeRepository : ITvGenerationRepository
    {
        public FakeRepository(PublishedTvGeneration? published = null)
        {
            Published = published;
        }

        public List<string> Operations { get; } = [];
        public TvGenerationDraft? Staged { get; private set; }
        public PublishedTvGeneration? Published { get; private set; }

        public bool FailPublication { get; set; }

        public Task StageAsync(TvGenerationDraft draft, CancellationToken cancellationToken)
        {
            Operations.Add("stage");
            Staged = draft;
            return Task.CompletedTask;
        }

        public Task PublishAsync(
            TvGenerationManifest manifest,
            CancellationToken cancellationToken)
        {
            Operations.Add("publish");
            if (FailPublication)
            {
                throw new InvalidOperationException("publication_failed");
            }

            Published = new PublishedTvGeneration(manifest, Staged!.Shows);
            return Task.CompletedTask;
        }

        public Task<PublishedTvGeneration?> GetPublishedAsync(
            CancellationToken cancellationToken) => Task.FromResult(Published);
    }

    private sealed class FakeRetentionService : ITvGenerationRetentionService
    {
        public Task PruneRequiredAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task PruneBestEffortAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FixedTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }
}
