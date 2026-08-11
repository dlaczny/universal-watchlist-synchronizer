using FluentAssertions;
using MongoDB.Bson;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TvSchemaV3PersistenceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FromDomain_V3Show_UsesTmdbIdentityAndOmitsLegacyTraktFields()
    {
        TvEpisodeProgress episode = TvEpisodeProgress.CreateV3(
            tmdbEpisodeId: 456,
            seasonNumber: 1,
            episodeNumber: 1,
            title: null,
            airedAt: Now.AddDays(-1),
            watched: true,
            watchedAt: Now.AddHours(-1));
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvShow show = TvShow.CreateV3(
            tmdbId: 123,
            tvdbId: 789,
            imdbId: "tt1234567",
            identityStatus: TvIdentityStatus.Verified,
            title: "Synthetic",
            year: 2026,
            overview: null,
            posterUrl: null,
            backdropUrl: null,
            sourceStatus: "returning_series",
            sourceMembership: new TvSourceMembership(true, false),
            airedEpisodes: 1,
            completedEpisodes: 1,
            lastWatchedEpisode: episode,
            nextEpisode: null,
            seasons:
            [
                new TvSeasonProgress(1, 1, 1, false, availability, [episode])
            ],
            availability,
            lifecycleState: TvLifecycleState.Active,
            lastLifecycleEvent: "tv:tmdb:123:1:added",
            lifecycleVersion: 1,
            missingScheduledConfirmations: 0,
            addedAt: Now,
            updatedAt: Now,
            metadataFetchedAt: Now,
            generationId: "generation-v3");

        MongoTvShowDocument document = MongoTvShowDocument.FromDomain(show);
        BsonDocument bson = document.ToBsonDocument();

        document.SchemaVersion.Should().Be("3");
        document.Id.Should().Be("generation:generation-v3:tmdb:123");
        document.TmdbId.Should().Be(123);
        document.SourceMembership.Should().NotBeNull();
        document.SourceMembership!.ScrobWatchlist.Should().BeTrue();
        document.SourceMembership.ScrobNextUp.Should().BeFalse();
        bson.Contains("traktId").Should().BeFalse();
        bson.Contains("traktStatus").Should().BeFalse();
        bson["seasons"][0]["episodes"][0].AsBsonDocument
            .Contains("traktEpisodeId").Should().BeFalse();
        bson["seasons"][0]["episodes"][0]["tmdbEpisodeId"].AsInt32.Should().Be(456);
        document.ToDomain().Should().BeEquivalentTo(show);
    }

    [Fact]
    public void Manifest_V3_PersistsMatchedScrobEvidenceAndOmitsLegacyActivity()
    {
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            1,
            ComputeWatchlistHash(123),
            3,
            new ScrobCompletedHistoryEvent(9, 123, 1, 1, Now.AddHours(-1)),
            new string('b', 64));
        TvShow show = CreateShow();
        TvSnapshotValidator validator = new();
        TvGenerationDraft draft = TvGenerationDraft.CreateV3(
            "generation-v3",
            TvGenerationKind.ScheduledFull,
            Now,
            Now.AddMinutes(1),
            fingerprint,
            fingerprint,
            watchlistItemCount: 1,
            completedHistoryItemCount: 3,
            nextUpItemCount: 0,
            [show],
            [],
            []);
        TvGenerationManifest manifest = TvGenerationManifest.CreateV3(
            draft,
            previousGenerationId: "generation-v2",
            publishedAt: Now.AddMinutes(2),
            providerEnrichmentCompletedAt: Now.AddMinutes(1));

        MongoTvSyncManifestDocument document =
            MongoTvSyncManifestDocument.FromDomain(manifest, showCount: 1);
        BsonDocument bson = document.ToBsonDocument();

        validator.Validate(draft);
        validator.Validate(manifest);
        document.SchemaVersion.Should().Be("3");
        document.SourceFingerprintBefore.Should().NotBeNull();
        document.SourceFingerprintAfter.Should().Be(document.SourceFingerprintBefore);
        document.CompletedHistoryItemCount.Should().Be(3);
        document.NextUpItemCount.Should().Be(0);
        bson.Contains("activityShowWatchlistedAt").Should().BeFalse();
        bson.Contains("activityEpisodeWatchedAt").Should().BeFalse();
        bson.Contains("progressPageCount").Should().BeFalse();
        document.ToDomain().Should().BeEquivalentTo(manifest);
        MongoTvPublishedPointerDocument pointer =
            MongoTvPublishedPointerDocument.FromManifest(document);
        pointer.SchemaVersion.Should().Be("3");
    }

    [Fact]
    public void Validate_V3Draft_WhenMembershipCountsDoNotMatchSourceEvidence_Rejects()
    {
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            1,
            ComputeWatchlistHash(123),
            0,
            null,
            new string('b', 64));
        TvGenerationDraft draft = TvGenerationDraft.CreateV3(
            "generation-v3-count-mismatch",
            TvGenerationKind.ScheduledFull,
            Now,
            Now.AddMinutes(1),
            fingerprint,
            fingerprint,
            watchlistItemCount: 1,
            completedHistoryItemCount: 0,
            nextUpItemCount: 1,
            [CreateShow() with { GenerationId = "generation-v3-count-mismatch" }],
            [],
            []);

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    [Fact]
    public void Validate_V3Draft_AllowsRawListCountToIncludeIgnoredNonSeriesItems()
    {
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            2,
            ComputeWatchlistHash(123),
            0,
            null,
            new string('b', 64));
        TvGenerationDraft draft = TvGenerationDraft.CreateV3(
            "generation-v3-filtered-count",
            TvGenerationKind.ScheduledFull,
            Now,
            Now.AddMinutes(1),
            fingerprint,
            fingerprint,
            watchlistItemCount: 1,
            completedHistoryItemCount: 0,
            nextUpItemCount: 0,
            [CreateShow() with { GenerationId = "generation-v3-filtered-count" }],
            [],
            []);

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().NotThrow();
    }

    [Fact]
    public void Validate_V3Draft_WhenFilteredWatchlistExceedsRawCount_Rejects()
    {
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            0,
            ComputeWatchlistHash(123),
            0,
            null,
            new string('b', 64));
        TvGenerationDraft draft = TvGenerationDraft.CreateV3(
            "generation-v3-impossible-count",
            TvGenerationKind.ScheduledFull,
            Now,
            Now.AddMinutes(1),
            fingerprint,
            fingerprint,
            watchlistItemCount: 1,
            completedHistoryItemCount: 0,
            nextUpItemCount: 0,
            [CreateShow() with { GenerationId = "generation-v3-impossible-count" }],
            [],
            []);

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    [Fact]
    public void Validate_V3Draft_WhenWatchlistMembershipHashDoesNotMatchRows_Rejects()
    {
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            1,
            ComputeWatchlistHash(999),
            0,
            null,
            new string('b', 64));
        TvGenerationDraft draft = TvGenerationDraft.CreateV3(
            "generation-v3-membership-mismatch",
            TvGenerationKind.ScheduledFull,
            Now,
            Now.AddMinutes(1),
            fingerprint,
            fingerprint,
            watchlistItemCount: 1,
            completedHistoryItemCount: 0,
            nextUpItemCount: 0,
            [CreateShow() with { GenerationId = "generation-v3-membership-mismatch" }],
            [],
            []);

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    private static TvShow CreateShow()
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        return TvShow.CreateV3(
            tmdbId: 123,
            tvdbId: 789,
            imdbId: "tt1234567",
            identityStatus: TvIdentityStatus.Verified,
            title: "Synthetic",
            year: 2026,
            overview: null,
            posterUrl: null,
            backdropUrl: null,
            sourceStatus: "returning_series",
            sourceMembership: new TvSourceMembership(true, false),
            airedEpisodes: 0,
            completedEpisodes: 0,
            lastWatchedEpisode: null,
            nextEpisode: null,
            seasons: [],
            availability,
            lifecycleState: TvLifecycleState.Active,
            lastLifecycleEvent: "tv:tmdb:123:1:added",
            lifecycleVersion: 1,
            missingScheduledConfirmations: 0,
            addedAt: Now,
            updatedAt: Now,
            metadataFetchedAt: Now,
            generationId: "generation-v3");
    }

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
}
