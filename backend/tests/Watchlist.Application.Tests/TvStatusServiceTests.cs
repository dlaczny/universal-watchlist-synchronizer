using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class TvStatusServiceTests
{
    [Fact]
    public async Task Status_ReportsSourceGenerationAndLifecycleCounts()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-08-05T13:00:00Z");
        TvStatusService service = new(
            new FakeRepository(CreatePublishedGeneration(now.AddHours(-1))),
            new FixedTimeProvider(now));

        TvSyncStatusDto status = await service.GetStatusAsync(CancellationToken.None);

        status.SourceStatus.Should().Be("ready");
        status.LastSourcePoll.Should().Be(now.AddHours(-1));
        status.LastCompleteGeneration.Should().Be(now.AddHours(-1));
        status.GenerationAge.Should().Be(TimeSpan.FromHours(1));
        status.ScrobWatchlistCount.Should().Be(2);
        status.CompletedHistoryCount.Should().Be(3);
        status.NextUpCount.Should().Be(1);
        status.ActiveCount.Should().Be(1);
        status.CaughtUpCount.Should().Be(1);
        status.SourceRemovedCount.Should().Be(1);
        status.ProviderErrorCount.Should().Be(1);
        status.MutationCapable.Should().BeFalse();
    }

    [Fact]
    public async Task Status_SchemaV2CurrentGeneration_FailsClosed()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-08-05T13:00:00Z");
        PublishedTvGeneration published = CreatePublishedGeneration(now.AddHours(-1)) with
        {
            Manifest = CreatePublishedGeneration(now.AddHours(-1)).Manifest with
            {
                SchemaVersion = "2"
            }
        };
        TvStatusService service = new(
            new FakeRepository(published),
            new FixedTimeProvider(now));

        Func<Task> action = async () => await service.GetStatusAsync(CancellationToken.None);

        TvPublishedGenerationInvalidException exception = (await action.Should()
            .ThrowAsync<TvPublishedGenerationInvalidException>()).Which;
        exception.Code.Should().Be("tv_status_schema_v3_required");
    }

    [Fact]
    public async Task Status_ProviderErrorCount_UsesOnlyCanonicalProviderFailures()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-08-05T13:00:00Z");
        PublishedTvGeneration source = CreatePublishedGeneration(now.AddHours(-1));
        PublishedTvGeneration published = source with
        {
            Manifest = source.Manifest with
            {
                EnrichmentErrors =
                [
                    "tmdb_id=1;stage=show_providers;code=tmdb_unavailable",
                    "tmdb_id=1;stage=season_1_providers;code=tmdb_parse_error",
                    "tmdb_id=1;stage=identity;code=tvdb_missing",
                    "malformed"
                ]
            }
        };
        TvStatusService service = new(
            new FakeRepository(published),
            new FixedTimeProvider(now));

        TvSyncStatusDto status = await service.GetStatusAsync(CancellationToken.None);

        status.ProviderErrorCount.Should().Be(2);
    }

    private static PublishedTvGeneration CreatePublishedGeneration(DateTimeOffset time)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvShow[] shows =
        [
            CreateShow(1, TvLifecycleState.Active, availability, time),
            CreateShow(2, TvLifecycleState.CaughtUp, availability, time),
            CreateShow(3, TvLifecycleState.SourceRemoved, availability, time)
        ];
        ScrobTvSourceFingerprint fingerprint = new(
            7,
            time.AddMinutes(-5),
            2,
            new string('a', 64),
            3,
            new ScrobCompletedHistoryEvent(99, 1, 1, 1, time.AddDays(-1)),
            new string('b', 64));
        TvGenerationManifest manifest = new(
            "tv-status", null, TvGenerationKind.ScheduledFull, time.AddMinutes(-1), time, time,
            null, null, 2, null, 3, "scrob-v1", new Dictionary<string, string>(),
            "membership", "progress", null, null, null, "valid", [], [], [], false,
            ["worker_tv_mutation_disabled"],
            ["tmdb_id=1;stage=show_providers;code=tmdb_unavailable"])
        {
            SchemaVersion = "3",
            SourceFingerprintBefore = fingerprint,
            SourceFingerprintAfter = fingerprint,
            CompletedHistoryItemCount = 3,
            NextUpItemCount = 1,
            FilteredNextUpIdentityHash = new string('b', 64),
            LastScheduledFullAt = time
        };
        return new PublishedTvGeneration(manifest, shows);
    }

    private static TvShow CreateShow(
        int tmdbId,
        TvLifecycleState state,
        TvProviderAvailability availability,
        DateTimeOffset time) => TvShow.CreateV3(
            tmdbId,
            tmdbId,
            null,
            TvIdentityStatus.Verified,
            "Synthetic Show",
            null,
            null,
            null,
            null,
            "returning_series",
            new TvSourceMembership(state == TvLifecycleState.Active, false),
            0,
            0,
            null,
            null,
            [],
            availability,
            state,
            state == TvLifecycleState.Active ? null : "lifecycle_event",
            state == TvLifecycleState.Active ? 1 : 2,
            state == TvLifecycleState.SourceRemoved ? 2 : 0,
            time,
            time,
            time,
            "tv-status");

    private sealed class FakeRepository(PublishedTvGeneration published) : ITvGenerationRepository
    {
        public Task StageAsync(TvGenerationDraft draft, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task PublishAsync(TvGenerationManifest manifest, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PublishedTvGeneration?>(published);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
