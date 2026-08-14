using System.Text.Json;
using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class TvExportServiceTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Export_MapsOnlyThePublishedSchemaV3Generation()
    {
        TvExportService service = new(new FakeRepository(CreatePublishedGeneration()));

        WorkerTvSnapshotDto? snapshot = await service.GetTvSyncSnapshotAsync(CancellationToken.None);

        snapshot.Should().NotBeNull();
        snapshot!.SchemaVersion.Should().Be("3");
        snapshot.GenerationId.Should().Be("tv-generation");
        snapshot.ScrobWatchlistCount.Should().Be(1);
        snapshot.CompletedHistoryCount.Should().Be(1);
        snapshot.NextUpCount.Should().Be(1);
        snapshot.MutationCapable.Should().BeFalse();
        snapshot.DestinationSync.Should().Be(new WorkerTvDestinationSyncDto(true, []));
        WorkerTvShowDto show = snapshot.Shows.Should().ContainSingle().Which;
        show.TmdbId.Should().Be(72);
        show.SourceStatus.Should().Be("returning_series");
        show.SourceMembership.Should().Be(new TvSourceMembershipDto(true, true));
        show.LifecycleState.Should().Be("active");
        show.AnyRegularSeasonAvailability.Should().Be("available");
        WorkerTvSeasonDto season = show.Seasons.Should().ContainSingle().Which;
        season.SeasonNumber.Should().Be(1);
        season.PolandAvailability.State.Should().Be("available");
        WorkerTvEpisodeDto episode = season.Episodes.Should().ContainSingle().Which;
        episode.TmdbEpisodeId.Should().Be(700);
        episode.SeasonNumber.Should().Be(1);
        episode.EpisodeNumber.Should().Be(1);
    }

    [Fact]
    public async Task Export_SerializedSchemaV3ShapeContainsNoTraktFields()
    {
        TvExportService service = new(new FakeRepository(CreatePublishedGeneration()));
        WorkerTvSnapshotDto? snapshot = await service.GetTvSyncSnapshotAsync(CancellationToken.None);

        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        using JsonDocument document = JsonDocument.Parse(json);

        JsonElement root = document.RootElement;
        root.GetProperty("schemaVersion").GetString().Should().Be("3");
        JsonElement show = root.GetProperty("shows")[0];
        show.GetProperty("tmdbId").GetInt32().Should().Be(72);
        show.GetProperty("sourceMembership").GetProperty("scrobWatchlist")
            .GetBoolean().Should().BeTrue();
        show.GetProperty("anyRegularSeasonAvailability").GetString().Should().Be("available");
        JsonElement episode = show.GetProperty("seasons")[0].GetProperty("episodes")[0];
        episode.GetProperty("tmdbEpisodeId").GetInt32().Should().Be(700);
        AssertNoLegacyTraktFields(json);
    }

    [Theory]
    [InlineData("2", "valid", "tv_export_schema_v3_required")]
    [InlineData("3", "invalid", "tv_export_generation_invalid")]
    public async Task Export_IncompatibleCurrentGeneration_FailsClosed(
        string schemaVersion,
        string validationStatus,
        string expectedCode)
    {
        TvExportService service = new(new FakeRepository(
            CreatePublishedGeneration(schemaVersion, validationStatus)));

        Func<Task> action = async () =>
            await service.GetTvSyncSnapshotAsync(CancellationToken.None);

        TvPublishedGenerationInvalidException exception = (await action.Should()
            .ThrowAsync<TvPublishedGenerationInvalidException>()).Which;
        exception.Code.Should().Be(expectedCode);
    }

    [Theory]
    [InlineData(TvIdentityStatus.Verified, null, false, "identity_missing_tvdb")]
    [InlineData(TvIdentityStatus.Verified, 0, false, "identity_missing_tvdb")]
    [InlineData(TvIdentityStatus.Missing, 71, false, "identity_missing_tvdb")]
    [InlineData(TvIdentityStatus.Conflict, 71, false, "identity_conflict")]
    [InlineData(TvIdentityStatus.LegacyUnresolved, 71, false, "identity_missing_tvdb")]
    [InlineData(TvIdentityStatus.Verified, 71, true, null)]
    public async Task Export_SonarrDesireRequiresVerifiedPositiveTvdbIdentity(
        TvIdentityStatus identityStatus,
        int? tvdbId,
        bool expectedDesired,
        string? expectedBlocker)
    {
        PublishedTvGeneration source = CreatePublishedGeneration();
        PublishedTvGeneration published = source with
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
        TvExportService service = new(new FakeRepository(published));

        WorkerTvSnapshotDto? snapshot = await service
            .GetTvSyncSnapshotAsync(CancellationToken.None);

        WorkerTvShowDto show = snapshot!.Shows.Should().ContainSingle().Which;
        show.SonarrDesired.Should().Be(expectedDesired);
        show.SonarrMonitoredDesired.Should().Be(expectedDesired);
        if (expectedBlocker is null)
        {
            show.Blockers.Should().BeEmpty();
        }
        else
        {
            show.Blockers.Should().ContainSingle().Which.Should().Be(expectedBlocker);
        }
    }

    private static PublishedTvGeneration CreatePublishedGeneration(
        string schemaVersion = "3",
        string validationStatus = "valid")
    {
        DateTimeOffset timestamp = DateTimeOffset.Parse("2026-08-05T12:00:00Z");
        TvProviderAvailability availability = new(
            TvProviderState.Available,
            "PL",
            timestamp,
            null,
            [new TvProviderOffer(8, "Provider", TvProviderCategory.Flatrate, null)]);
        TvEpisodeProgress episode = TvEpisodeProgress.CreateV3(
            700,
            1,
            1,
            "Episode",
            timestamp.AddDays(-1),
            false,
            null);
        TvShow show = TvShow.CreateV3(
            72,
            71,
            "tt0000070",
            TvIdentityStatus.Verified,
            "Synthetic Show",
            2026,
            null,
            null,
            null,
            "returning_series",
            new TvSourceMembership(true, true),
            1,
            0,
            null,
            episode,
            [new TvSeasonProgress(1, 1, 0, false, availability, [episode])],
            availability,
            TvLifecycleState.Active,
            null,
            1,
            0,
            timestamp.AddDays(-2),
            timestamp,
            timestamp,
            "tv-generation");
        ScrobTvSourceFingerprint fingerprint = new(
            7,
            timestamp.AddMinutes(-2),
            1,
            new string('a', 64),
            1,
            new ScrobCompletedHistoryEvent(99, 72, 1, 1, timestamp.AddDays(-1)),
            new string('b', 64));
        TvGenerationManifest manifest = new(
            "tv-generation", null, TvGenerationKind.ScheduledFull,
            timestamp.AddMinutes(-1), timestamp, timestamp, null, null, 1, null, 1,
            "scrob-v1", new Dictionary<string, string>(), "membership", "progress",
            null, null, timestamp, validationStatus, [], [], [], false,
            ["plex_history_phase_not_implemented", "worker_tv_mutation_disabled"], [])
        {
            SchemaVersion = schemaVersion,
            SourceFingerprintBefore = fingerprint,
            SourceFingerprintAfter = fingerprint,
            CompletedHistoryItemCount = 1,
            NextUpItemCount = 1,
            FilteredNextUpIdentityHash = new string('b', 64),
            LastScheduledFullAt = timestamp
        };
        return new PublishedTvGeneration(manifest, [show]);
    }

    private static void AssertNoLegacyTraktFields(string json)
    {
        string[] forbidden = ["traktId", "traktEpisodeId", "traktStatus", "inTraktWatchlist"];
        foreach (string field in forbidden)
        {
            json.Contains(field, StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        }
    }

    private sealed class FakeRepository(PublishedTvGeneration published) : ITvGenerationRepository
    {
        public Task StageAsync(TvGenerationDraft draft, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task PublishAsync(TvGenerationManifest manifest, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PublishedTvGeneration?>(published);
    }
}
