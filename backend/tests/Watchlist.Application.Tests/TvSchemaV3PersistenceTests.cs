using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TvSchemaV3PersistenceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ScrobFingerprintConstruction_DefaultOrInconsistentEvidence_Rejects()
    {
        string hash = new('0', 64);
        ScrobCompletedHistoryEvent validNewest = new(1, 123, 1, 1, Now.AddMinutes(-1));
        ScrobCompletedHistoryEvent missingTimestamp = new(1, 123, 1, 1, null);

        Action defaultListTimestamp = () => _ = new ScrobTvSourceFingerprint(
            42, default, 0, hash, 0, null, hash);
        Action emptyHistoryWithNewest = () => _ = new ScrobTvSourceFingerprint(
            42, Now, 0, hash, 0, validNewest, hash);
        Action nonemptyHistoryWithoutNewest = () => _ = new ScrobTvSourceFingerprint(
            42, Now, 0, hash, 1, null, hash);
        Action nonemptyHistoryWithoutNewestTimestamp = () => _ =
            new ScrobTvSourceFingerprint(
                42, Now, 0, hash, 1, missingTimestamp, hash);

        defaultListTimestamp.Should().Throw<ArgumentException>();
        emptyHistoryWithNewest.Should().Throw<ArgumentException>();
        nonemptyHistoryWithoutNewest.Should().Throw<ArgumentException>();
        nonemptyHistoryWithoutNewestTimestamp.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Validate_V3Evidence_AllowsFiveMinuteSkewAndRejectsAnythingLater()
    {
        TvGenerationDraft source = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-evidence-skew",
            123,
            "Synthetic",
            Now);
        ScrobTvSourceFingerprint boundary = source.SourceFingerprintAfter! with
        {
            ListUpdatedAt = source.CompletedAt.AddMinutes(5)
        };
        TvGenerationDraft accepted = source with
        {
            SourceFingerprintBefore = boundary,
            SourceFingerprintAfter = boundary
        };
        ScrobTvSourceFingerprint tooLate = boundary with
        {
            ListUpdatedAt = boundary.ListUpdatedAt.AddTicks(1)
        };
        TvGenerationDraft rejected = source with
        {
            SourceFingerprintBefore = tooLate,
            SourceFingerprintAfter = tooLate
        };

        new TvSnapshotValidator().Invoking(value => value.Validate(accepted))
            .Should().NotThrow();
        new TvSnapshotValidator().Invoking(value => value.Validate(rejected))
            .Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    [Theory]
    [InlineData("missing_list_timestamp")]
    [InlineData("default_list_timestamp")]
    [InlineData("future_list_timestamp")]
    [InlineData("nonempty_history_without_newest")]
    [InlineData("empty_history_with_newest")]
    [InlineData("nonempty_history_without_newest_timestamp")]
    [InlineData("future_newest_timestamp")]
    public void PersistedV3Manifest_TamperedScrobEvidence_FailsClosed(string tampering)
    {
        TvGenerationDraft draft = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-tampered-evidence",
            123,
            "Synthetic",
            Now);
        TvGenerationManifest manifest = TvMongoGenerationTestData.CreateManifest(draft);
        BsonDocument bson = MongoTvSyncManifestDocument.FromDomain(manifest, showCount: 1)
            .ToBsonDocument();
        foreach (string field in new[] { "sourceFingerprintBefore", "sourceFingerprintAfter" })
        {
            BsonDocument fingerprint = bson[field].AsBsonDocument;
            switch (tampering)
            {
                case "missing_list_timestamp":
                    fingerprint.Remove("listUpdatedAt");
                    break;
                case "default_list_timestamp":
                    fingerprint["listUpdatedAt"] = EncodeDateTimeOffset(default);
                    break;
                case "future_list_timestamp":
                    fingerprint["listUpdatedAt"] = EncodeDateTimeOffset(
                        manifest.CompletedAt.AddMinutes(5).AddTicks(1));
                    break;
                case "nonempty_history_without_newest":
                    fingerprint["historyTotalCount"] = 1;
                    fingerprint.Remove("newestCompletedEvent");
                    break;
                case "empty_history_with_newest":
                    fingerprint["newestCompletedEvent"] = EncodeHistoryEvent(
                        Now.AddMinutes(-1));
                    break;
                case "nonempty_history_without_newest_timestamp":
                    fingerprint["historyTotalCount"] = 1;
                    fingerprint["newestCompletedEvent"] = EncodeHistoryEvent(null);
                    break;
                case "future_newest_timestamp":
                    fingerprint["historyTotalCount"] = 1;
                    fingerprint["newestCompletedEvent"] = EncodeHistoryEvent(
                        manifest.CompletedAt.AddMinutes(5).AddTicks(1));
                    break;
                default:
                    throw new InvalidOperationException();
            }
        }

        Action action = () =>
        {
            MongoTvSyncManifestDocument persisted =
                BsonSerializer.Deserialize<MongoTvSyncManifestDocument>(bson);
            TvGenerationManifest restored = persisted.ToDomain();
            new TvSnapshotValidator().Validate(restored);
        };

        if (tampering.StartsWith("future_", StringComparison.Ordinal))
        {
            action.Should().Throw<TvSourceSnapshotRejectedException>()
                .WithMessage("tv_generation_scrob_evidence_invalid");
        }
        else
        {
            action.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void V3GenerationContracts_ExposeExplicitFilteredNextUpIdentityHash()
    {
        typeof(TvGenerationDraft).GetProperty("FilteredNextUpIdentityHash")
            .Should().NotBeNull();
        typeof(TvGenerationManifest).GetProperty("FilteredNextUpIdentityHash")
            .Should().NotBeNull();
    }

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
            ComputeNextUpHash());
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
            filteredNextUpIdentityHash: ComputeNextUpHash(),
            [show],
            [],
            []);
        TvGenerationManifest manifest = TvGenerationManifest.CreateV3(
            draft,
            previousGenerationId: "generation-v2",
            publishedAt: Now.AddMinutes(2),
            providerEnrichmentCompletedAt: Now.AddMinutes(1));

        draft.ActivityBefore.Should().BeNull();
        draft.ActivityAfter.Should().BeNull();
        ((object?)draft.WatchlistPageCount).Should().BeNull();
        ((object?)draft.ProgressPageCount).Should().BeNull();
        manifest.ActivityCursor.Should().BeNull();
        ((object?)manifest.WatchlistPageCount).Should().BeNull();
        ((object?)manifest.ProgressPageCount).Should().BeNull();
        draft.FilteredNextUpIdentityHash.Should().Be(ComputeNextUpHash());
        manifest.FilteredNextUpIdentityHash.Should().Be(draft.FilteredNextUpIdentityHash);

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
        document.FilteredNextUpIdentityHash.Should().Be(ComputeNextUpHash());
        ((object?)document.ActivityShowWatchlistedAt).Should().BeNull();
        ((object?)document.ActivityEpisodeWatchedAt).Should().BeNull();
        ((object?)document.WatchlistPageCount).Should().BeNull();
        ((object?)document.ProgressPageCount).Should().BeNull();
        bson.Contains("activityShowWatchlistedAt").Should().BeFalse();
        bson.Contains("activityEpisodeWatchedAt").Should().BeFalse();
        bson.Contains("progressPageCount").Should().BeFalse();
        bson["filteredNextUpIdentityHash"].AsString.Should().Be(ComputeNextUpHash());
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
            ComputeNextUpHash());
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
            filteredNextUpIdentityHash: ComputeNextUpHash(),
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
            ComputeNextUpHash());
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
            filteredNextUpIdentityHash: ComputeNextUpHash(),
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
            ComputeNextUpHash());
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
            filteredNextUpIdentityHash: ComputeNextUpHash(),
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
            ComputeNextUpHash());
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
            filteredNextUpIdentityHash: ComputeNextUpHash(),
            [CreateShow() with { GenerationId = "generation-v3-membership-mismatch" }],
            [],
            []);

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    [Fact]
    public void Validate_V3Draft_WhenFilteredNextUpIdentityHashDoesNotMatchRows_Rejects()
    {
        ScrobCompletedHistoryEvent newest = new(
            1,
            123,
            1,
            1,
            Now.AddDays(-1));
        ScrobTvSourceFingerprint fingerprint = new(
            42,
            Now.AddMinutes(-5),
            0,
            ComputeWatchlistHash(),
            1,
            newest,
            ComputeNextUpHash(new ScrobNextUpShow(123, 456, 1, 2)));
        TvGenerationDraft draft = TvGenerationDraft.CreateV3(
            "generation-v3-next-up-mismatch",
            TvGenerationKind.ScheduledFull,
            Now,
            Now.AddMinutes(1),
            fingerprint,
            fingerprint,
            watchlistItemCount: 0,
            completedHistoryItemCount: 1,
            nextUpItemCount: 1,
            filteredNextUpIdentityHash: ComputeNextUpHash(
                new ScrobNextUpShow(123, 999, 1, 2)),
            [CreateNextUpShow("generation-v3-next-up-mismatch")],
            [],
            []);

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    [Fact]
    public void Validate_V3Draft_WhenLegacyActivityEvidenceIsPresent_Rejects()
    {
        TvGenerationDraft draft = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-legacy-evidence",
            123,
            "Synthetic",
            Now) with
        {
            ActivityBefore = new TraktActivityCursor(Now.AddMinutes(-2), Now.AddMinutes(-1)),
            ActivityAfter = new TraktActivityCursor(Now.AddMinutes(-2), Now.AddMinutes(-1)),
            WatchlistPageCount = 1,
            ProgressPageCount = 1
        };

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_generation_scrob_evidence_invalid");
    }

    [Theory]
    [InlineData(TvIdentityStatus.Verified, null)]
    [InlineData(TvIdentityStatus.Verified, 0)]
    [InlineData(TvIdentityStatus.Missing, 100123)]
    [InlineData(TvIdentityStatus.LegacyUnresolved, 100123)]
    public void Validate_V3Draft_WhenIdentityStateAndTvdbIdAreInconsistent_Rejects(
        TvIdentityStatus identityStatus,
        int? tvdbId)
    {
        TvGenerationDraft source = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-identity-invalid",
            123,
            "Synthetic",
            Now);
        TvGenerationDraft draft = source with
        {
            Shows =
            [
                source.Shows[0] with
                {
                    IdentityStatus = identityStatus,
                    TvdbId = tvdbId
                }
            ]
        };

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_snapshot_show_identity_invalid");
    }

    [Theory]
    [InlineData(TvIdentityStatus.Verified, 100123)]
    [InlineData(TvIdentityStatus.Missing, null)]
    [InlineData(TvIdentityStatus.Conflict, 100123)]
    public void Validate_V3Draft_WhenIdentityStateAndTvdbIdAreConsistent_Succeeds(
        TvIdentityStatus identityStatus,
        int? tvdbId)
    {
        TvGenerationDraft source = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-identity-valid",
            123,
            "Synthetic",
            Now);
        TvGenerationDraft draft = source with
        {
            Shows =
            [
                source.Shows[0] with
                {
                    IdentityStatus = identityStatus,
                    TvdbId = tvdbId
                }
            ]
        };

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().NotThrow();
    }

    [Theory]
    [InlineData(TvProviderCategory.Flatrate)]
    [InlineData(TvProviderCategory.Free)]
    [InlineData(TvProviderCategory.Ads)]
    public void Validate_V3ConfirmedUnavailableWithStreamingOffer_Rejects(
        TvProviderCategory category)
    {
        TvGenerationDraft source = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-provider-streaming",
            123,
            "Synthetic",
            Now);
        TvProviderAvailability invalid = new(
            TvProviderState.ConfirmedUnavailable,
            "PL",
            Now.AddMinutes(-1),
            null,
            [new TvProviderOffer(119, "Owned streaming", category, null)]);
        TvGenerationDraft draft = source with
        {
            Shows = [source.Shows[0] with { Availability = invalid }]
        };

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_snapshot_provider_invalid");
    }

    [Fact]
    public void Validate_V3ConfirmedUnavailableWithInvalidTransactionalOffer_Rejects()
    {
        TvGenerationDraft source = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-provider-invalid",
            123,
            "Synthetic",
            Now);
        TvProviderAvailability invalid = new(
            TvProviderState.ConfirmedUnavailable,
            "PL",
            Now.AddMinutes(-1),
            null,
            [new TvProviderOffer(0, "Invalid", TvProviderCategory.Rent, null)]);
        TvGenerationDraft draft = source with
        {
            Shows = [source.Shows[0] with { Availability = invalid }]
        };

        Action action = () => new TvSnapshotValidator().Validate(draft);

        action.Should().Throw<TvSourceSnapshotRejectedException>()
            .WithMessage("tv_snapshot_provider_offer_invalid");
    }

    [Fact]
    public void ToDomain_V3ManifestWithPersistedLegacyActivityEvidence_Rejects()
    {
        TvGenerationDraft draft = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-persisted-legacy-evidence",
            123,
            "Synthetic",
            Now);
        TvGenerationManifest manifest = TvMongoGenerationTestData.CreateManifest(draft);
        BsonDocument bson = MongoTvSyncManifestDocument.FromDomain(manifest, showCount: 1)
            .ToBsonDocument();
        bson["watchlistPageCount"] = 1;
        MongoTvSyncManifestDocument persisted =
            BsonSerializer.Deserialize<MongoTvSyncManifestDocument>(bson);

        Action action = () => persisted.ToDomain();

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("tv_generation_manifest_invalid");
    }

    [Fact]
    public void ToDomain_V3ManifestWithoutFilteredNextUpEvidence_Rejects()
    {
        TvGenerationDraft draft = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-missing-filtered-evidence",
            123,
            "Synthetic",
            Now);
        TvGenerationManifest manifest = TvMongoGenerationTestData.CreateManifest(draft);
        BsonDocument bson = MongoTvSyncManifestDocument.FromDomain(manifest, showCount: 1)
            .ToBsonDocument();
        bson.Remove("filteredNextUpIdentityHash");
        MongoTvSyncManifestDocument persisted =
            BsonSerializer.Deserialize<MongoTvSyncManifestDocument>(bson);

        Action action = () => persisted.ToDomain();

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("tv_generation_manifest_invalid");
    }

    [Fact]
    public void ManifestFactories_WhenGivenTheOtherSchema_Reject()
    {
        TvGenerationDraft v2 = TvMongoGenerationTestData.CreateDraft(
            "generation-v2-factory",
            42,
            "Legacy",
            Now);
        TvGenerationDraft v3 = TvMongoGenerationTestData.CreateV3Draft(
            "generation-v3-factory",
            123,
            "Source neutral",
            Now);

        Action phaseOne = () => TvGenerationManifest.CreatePhaseOne(
            v3,
            null,
            Now.AddMinutes(1),
            Now);
        Action sourceNeutral = () => TvGenerationManifest.CreateV3(
            v2,
            null,
            Now.AddMinutes(1),
            Now);

        phaseOne.Should().Throw<ArgumentException>()
            .WithMessage("tv_generation_schema_version_invalid*");
        sourceNeutral.Should().Throw<ArgumentException>()
            .WithMessage("tv_generation_schema_version_invalid*");
    }

    [Fact]
    public void Manifest_V2_RoundTripsRequiredLegacyActivityEvidence()
    {
        TvGenerationDraft draft = TvMongoGenerationTestData.CreateDraft(
            "generation-v2-round-trip",
            42,
            "Legacy",
            Now);
        TvGenerationManifest manifest = TvMongoGenerationTestData.CreateManifest(draft);

        BsonDocument bson = MongoTvSyncManifestDocument.FromDomain(manifest, showCount: 1)
            .ToBsonDocument();
        MongoTvSyncManifestDocument persisted =
            BsonSerializer.Deserialize<MongoTvSyncManifestDocument>(bson);
        TvGenerationManifest restored = persisted.ToDomain();

        bson.Contains("activityShowWatchlistedAt").Should().BeTrue();
        bson.Contains("activityEpisodeWatchedAt").Should().BeTrue();
        bson.Contains("watchlistPageCount").Should().BeTrue();
        bson.Contains("progressPageCount").Should().BeTrue();
        bson.Contains("filteredNextUpIdentityHash").Should().BeFalse();
        restored.FilteredNextUpIdentityHash.Should().BeNull();
        restored.Should().BeEquivalentTo(manifest);
        new TvSnapshotValidator().Invoking(value => value.Validate(restored))
            .Should().NotThrow();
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

    private static TvShow CreateNextUpShow(string generationId)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvEpisodeProgress watched = TvEpisodeProgress.CreateV3(
            455,
            1,
            1,
            null,
            Now.AddDays(-2),
            watched: true,
            Now.AddDays(-1));
        TvEpisodeProgress next = TvEpisodeProgress.CreateV3(
            456,
            1,
            2,
            null,
            Now.AddDays(-1),
            watched: false,
            watchedAt: null);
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
            sourceMembership: new TvSourceMembership(false, true),
            airedEpisodes: 2,
            completedEpisodes: 1,
            lastWatchedEpisode: watched,
            nextEpisode: next,
            seasons:
            [
                new TvSeasonProgress(1, 2, 1, false, availability, [watched, next])
            ],
            availability,
            lifecycleState: TvLifecycleState.Active,
            lastLifecycleEvent: "tv:tmdb:123:1:added",
            lifecycleVersion: 1,
            missingScheduledConfirmations: 0,
            addedAt: Now,
            updatedAt: Now,
            metadataFetchedAt: Now,
            generationId);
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

    private static BsonValue EncodeDateTimeOffset(DateTimeOffset value)
    {
        return new MongoScrobTvSourceFingerprintDocument
        {
            ListUpdatedAt = value
        }.ToBsonDocument()["listUpdatedAt"];
    }

    private static BsonDocument EncodeHistoryEvent(DateTimeOffset? watchedAt)
    {
        return new MongoScrobCompletedHistoryEventDocument
        {
            SourceEventId = 1,
            TmdbId = 123,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            WatchedAt = watchedAt
        }.ToBsonDocument();
    }

    private static string ComputeNextUpHash(params ScrobNextUpShow[] nextUp)
    {
        return ScrobTvSourceFingerprintBuilder.Build(
            new ScrobWatchlistRead(42, Now, 0, []),
            historyTotalCount: 0,
            newestCompletedEvent: null,
            nextUp).NextUpIdentityHash;
    }
}
