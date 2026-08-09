using System.Collections.Concurrent;
using FluentAssertions;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class TmdbTvEnrichmentServiceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-07-18T12:00:00Z");

    public static TheoryData<int?, int?, TvIdentityStatus, int?> IdentityCases => new()
    {
        { 121361, 121361, TvIdentityStatus.Verified, 121361 },
        { 121361, 999999, TvIdentityStatus.Conflict, 121361 },
        { 121361, null, TvIdentityStatus.Verified, 121361 },
        { null, 121361, TvIdentityStatus.Verified, 121361 },
        { null, null, TvIdentityStatus.Missing, null }
    };

    [Theory]
    [MemberData(nameof(IdentityCases))]
    public async Task EnrichAsync_ReconcilesExactTvdbIdentityWithoutOmittingShow(
        int? traktTvdbId,
        int? tmdbTvdbId,
        TvIdentityStatus expectedStatus,
        int? expectedTvdbId)
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(tmdbTvdbId);
        TmdbTvEnrichmentService service = CreateService(client);
        TraktShowMetadata source = SourceShow(traktTvdbId);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            source,
            [],
            null,
            Now,
            CancellationToken.None);

        result.Should().NotBeNull();
        result.Title.Should().Be("Game of Thrones");
        result.TmdbId.Should().Be(1399);
        result.TvdbId.Should().Be(expectedTvdbId);
        result.IdentityStatus.Should().Be(expectedStatus);
        if (expectedStatus == TvIdentityStatus.Conflict)
        {
            result.Errors.Should().ContainSingle().Which.Should().Be(
                "trakt_id=12345;tmdb_id=1399;stage=identity;code=tvdb_conflict");
        }
        else if (expectedStatus == TvIdentityStatus.Missing)
        {
            result.Errors.Should().ContainSingle().Which.Should().Be(
                "trakt_id=12345;tmdb_id=1399;stage=identity;code=tvdb_missing");
        }
        else
        {
            result.Errors.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task EnrichAsync_UsesStableConfiguredProviderIdsAndPreservesEveryCategory()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviders = ProviderData(
            [
                new TmdbTvProviderOfferDto(119, "Completely renamed", "flatrate", "/119.jpg"),
                new TmdbTvProviderOfferDto(1899, "Channel", "free", "/1899.jpg"),
                new TmdbTvProviderOfferDto(1773, "Sky", "ads", "/1773.jpg"),
                new TmdbTvProviderOfferDto(119, "Completely renamed", "rent", "/119-rent.jpg"),
                new TmdbTvProviderOfferDto(8, "Unowned", "buy", "/8.jpg")
            ]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.Availability.State.Should().Be(TvProviderState.Available);
        result.Availability.Region.Should().Be("PL");
        result.Availability.FetchedAt.Should().Be(Now);
        result.Availability.Link.Should().Be("https://tmdb.example/watch");
        result.Availability.Offers.Should().Equal(
            new TvProviderOffer(119, "Completely renamed", TvProviderCategory.Flatrate, "/119.jpg"),
            new TvProviderOffer(1899, "Channel", TvProviderCategory.Free, "/1899.jpg"),
            new TvProviderOffer(1773, "Sky", TvProviderCategory.Ads, "/1773.jpg"),
            new TvProviderOffer(119, "Completely renamed", TvProviderCategory.Rent, "/119-rent.jpg"));
    }

    [Theory]
    [InlineData("rent", false)]
    [InlineData("buy", false)]
    [InlineData("rent", true)]
    public async Task EnrichAsync_WhenShowHasOnlyOwnedTransactionalOffers_ReturnsConfirmedUnavailable(
        string ownedCategory,
        bool includeUnownedStreaming)
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        List<TmdbTvProviderOfferDto> offers =
        [
            new TmdbTvProviderOfferDto(119, "Owned transactional", ownedCategory, "/owned.jpg")
        ];
        if (includeUnownedStreaming)
        {
            offers.Add(new TmdbTvProviderOfferDto(
                8,
                "Unowned streaming",
                "flatrate",
                "/unowned.jpg"));
        }

        client.ShowProviders = ProviderData(offers);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.Availability.State.Should().Be(TvProviderState.ConfirmedUnavailable);
        result.Availability.Offers.Should().Equal(new TvProviderOffer(
            119,
            "Owned transactional",
            ownedCategory == "rent" ? TvProviderCategory.Rent : TvProviderCategory.Buy,
            "/owned.jpg"));
    }

    [Fact]
    public async Task EnrichAsync_WhenShowHasOwnedStreamingAndRent_ReturnsAvailableWithAllOwnedMetadata()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviders = ProviderData(
            [
                new TmdbTvProviderOfferDto(119, "Owned streaming", "free", "/free.jpg"),
                new TmdbTvProviderOfferDto(119, "Owned rent", "rent", "/rent.jpg")
            ]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.Availability.State.Should().Be(TvProviderState.Available);
        result.Availability.Offers.Should().Equal(
            new TvProviderOffer(119, "Owned streaming", TvProviderCategory.Free, "/free.jpg"),
            new TvProviderOffer(119, "Owned rent", TvProviderCategory.Rent, "/rent.jpg"));
    }

    [Fact]
    public async Task EnrichAsync_WhenPlPresentWithoutConfiguredIds_ReturnsConfirmedUnavailable()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviders = ProviderData(
            [new TmdbTvProviderOfferDto(8, "Netflix", "flatrate", "/8.jpg")]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(new TvProviderAvailability(
            TvProviderState.ConfirmedUnavailable,
            "PL",
            Now,
            "https://tmdb.example/watch",
            []));
    }

    [Fact]
    public async Task EnrichAsync_WhenPlRegionMissing_ReturnsUnknownNotConfirmedUnavailable()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviders = new TmdbTvProviderDataDto(
            "PL",
            TmdbProviderRegionPresence.Missing,
            Now,
            null,
            []);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
    }

    [Fact]
    public async Task EnrichAsync_WhenProviderUnavailableWithoutPreviousData_ReturnsUnknownAndRedactedError()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        string secret = "access-token-query-and-body-sentinel";
        client.ShowProviderException = new TmdbUnavailableException(secret);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
        result.Errors.Should().ContainSingle().Which.Should().Be(
            "trakt_id=12345;tmdb_id=1399;stage=show_providers;code=tmdb_unavailable");
        string rendered = string.Join(Environment.NewLine, result.Errors);
        rendered.Should().NotContain(secret);
    }

    [Fact]
    public async Task EnrichAsync_WhenProviderRefreshFailsWithOldOffers_MarksPriorDataStale()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviderException = new TmdbUnavailableException("raw-body-sentinel");
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-25),
            [new TvProviderOffer(119, "Prior", TvProviderCategory.Flatrate, "/prior.jpg")]);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(prior with { State = TvProviderState.Stale });
        result.Availability.Offers.Should().Equal(prior.Offers);
    }

    [Fact]
    public async Task EnrichAsync_WhenExpiredConfirmedUnavailableRefreshFails_ReturnsUnknown()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviderException = new TmdbUnavailableException("failure");
        TvShow previous = PreviousShow(
            Availability(TvProviderState.ConfirmedUnavailable, Now.AddHours(-25), []),
            Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
    }

    [Theory]
    [InlineData(TvProviderState.Available)]
    [InlineData(TvProviderState.ConfirmedUnavailable)]
    public async Task EnrichAsync_WhenProviderRefreshFailsWithFreshPrior_PreservesConfirmedState(
        TvProviderState state)
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviderException = new TmdbUnavailableException("failure");
        IReadOnlyList<TvProviderOffer> offers = state == TvProviderState.Available
            ? [new TvProviderOffer(119, "Prior", TvProviderCategory.Flatrate, null)]
            : [];
        TvProviderAvailability prior = Availability(state, Now.AddHours(-23), offers);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(prior);
    }

    [Fact]
    public async Task EnrichAsync_MapsShowAndEachNumberedSeasonIndependently()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2]);
        client.SeasonProviders[1] = ProviderData(
            [new TmdbTvProviderOfferDto(119, "Max", "flatrate", null)]);
        client.SeasonProviders[2] = ProviderData(
            [new TmdbTvProviderOfferDto(8, "Netflix", "flatrate", null)]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [2, 1],
            null,
            Now,
            CancellationToken.None);

        client.SeasonRequests.Should().Equal((1399, 1), (1399, 2));
        client.ScheduleRequests.Should().BeEquivalentTo(
            [(1399, 1), (1399, 2)]);
        result.Seasons.Select(season => season.SeasonNumber).Should().Equal(1, 2);
        result.ScheduleComplete.Should().BeTrue();
        result.SeasonAvailability.Keys.Should().Equal(1, 2);
        result.SeasonAvailability[1].State.Should().Be(TvProviderState.Available);
        result.SeasonAvailability[2].State.Should().Be(TvProviderState.ConfirmedUnavailable);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Available);
    }

    [Fact]
    public async Task EnrichAsync_WhenOneSeasonProviderFails_IsolatesFailureFromOtherSeason()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2]);
        client.SeasonProviderExceptions[1] = new TmdbUnavailableException("season-one-body");
        client.SeasonProviders[2] = ProviderData(
            [new TmdbTvProviderOfferDto(119, "Max", "flatrate", null)]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1, 2],
            null,
            Now,
            CancellationToken.None);

        result.SeasonAvailability[1].State.Should().Be(TvProviderState.Unknown);
        result.SeasonAvailability[2].State.Should().Be(TvProviderState.Available);
        result.Errors.Should().ContainSingle().Which.Should().Be(
            "trakt_id=12345;tmdb_id=1399;stage=season_1_providers;code=tmdb_unavailable");
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Available);
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshMetadataSeasonNumbersDifferFromCaller_RejectsBeforeProviders()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2]);
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> action = () => service.EnrichAsync(
            SourceShow(121361),
            [1],
            null,
            Now,
            CancellationToken.None);

        await action.Should().ThrowAsync<TmdbParseException>();
        client.MetadataRequests.Should().Equal(1399);
        client.ScheduleRequests.Should().BeEmpty();
        client.ShowProviderRequests.Should().BeEmpty();
        client.SeasonRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshSeasonSummaryIdentityDiffersFromSchedule_MarksScheduleIncomplete()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1]);
        client.SeasonHandler = (tmdbId, seasonNumber, cancellationToken) =>
        {
            TmdbTvSeasonDto season = new(
                9999,
                seasonNumber,
                Season(seasonNumber).Episodes);
            return Task.FromResult(season);
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            null,
            Now,
            CancellationToken.None);

        result.ScheduleComplete.Should().BeFalse();
        result.Seasons.Should().BeEmpty();
        result.Errors.Should().ContainSingle().Which.Should().Be(
            "trakt_id=12345;tmdb_id=1399;stage=season_1_schedule;code=tmdb_parse_error");
    }

    [Theory]
    [InlineData("rent", false)]
    [InlineData("buy", false)]
    [InlineData("rent", true)]
    public async Task EnrichAsync_WhenSeasonHasOnlyOwnedTransactionalOffers_DoesNotMakeAggregateAvailable(
        string ownedCategory,
        bool includeUnownedStreaming)
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1]);
        List<TmdbTvProviderOfferDto> offers =
        [
            new TmdbTvProviderOfferDto(119, "Owned transactional", ownedCategory, "/owned.jpg")
        ];
        if (includeUnownedStreaming)
        {
            offers.Add(new TmdbTvProviderOfferDto(
                8,
                "Unowned streaming",
                "ads",
                "/unowned.jpg"));
        }

        client.SeasonProviders[1] = ProviderData(offers);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            null,
            Now,
            CancellationToken.None);

        result.SeasonAvailability[1].State.Should().Be(
            TvProviderState.ConfirmedUnavailable);
        result.SeasonAvailability[1].Offers.Should().ContainSingle()
            .Which.Category.Should().Be(
                ownedCategory == "rent" ? TvProviderCategory.Rent : TvProviderCategory.Buy);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.ConfirmedUnavailable);
    }

    [Fact]
    public async Task EnrichAsync_WhenSeasonHasOwnedStreamingAndRent_MakesAggregateAvailableWithAllMetadata()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1]);
        client.SeasonProviders[1] = ProviderData(
            [
                new TmdbTvProviderOfferDto(119, "Owned streaming", "ads", "/ads.jpg"),
                new TmdbTvProviderOfferDto(119, "Owned rent", "rent", "/rent.jpg")
            ]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            null,
            Now,
            CancellationToken.None);

        result.SeasonAvailability[1].State.Should().Be(TvProviderState.Available);
        result.SeasonAvailability[1].Offers.Should().Equal(
            new TvProviderOffer(119, "Owned streaming", TvProviderCategory.Ads, "/ads.jpg"),
            new TvProviderOffer(119, "Owned rent", TvProviderCategory.Rent, "/rent.jpg"));
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Available);
    }

    [Fact]
    public async Task EnrichAsync_FetchesSchedulesWithAtMostFourConcurrentReadsAndOrdersOutput()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2, 3, 4, 5, 6]);
        object concurrencyLock = new();
        int activeReads = 0;
        int maximumReads = 0;
        client.SeasonHandler = async (tmdbId, seasonNumber, cancellationToken) =>
        {
            int currentReads = Interlocked.Increment(ref activeReads);
            lock (concurrencyLock)
            {
                maximumReads = Math.Max(maximumReads, currentReads);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            Interlocked.Decrement(ref activeReads);
            return Season(seasonNumber);
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [6, 2, 5, 1, 4, 3],
            null,
            Now,
            CancellationToken.None);

        maximumReads.Should().Be(4);
        client.ScheduleRequests.Should().HaveCount(6);
        result.Seasons.Select(season => season.SeasonNumber).Should().Equal(1, 2, 3, 4, 5, 6);
        result.ScheduleComplete.Should().BeTrue();
    }

    [Fact]
    public async Task EnrichAsync_WhenConcurrentScheduleReadsFailOutOfOrder_SortsErrorsAndDrainsAllReads()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2, 3]);
        int activeReads = 0;
        client.SeasonHandler = async (tmdbId, seasonNumber, cancellationToken) =>
        {
            Interlocked.Increment(ref activeReads);
            try
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds((4 - seasonNumber) * 20),
                    cancellationToken);
                throw seasonNumber switch
                {
                    1 => new TmdbUnavailableException("season-one-secret"),
                    2 => new TmdbParseException("season-two-secret"),
                    _ => new TmdbTvNotFoundException("season-three-secret")
                };
            }
            finally
            {
                Interlocked.Decrement(ref activeReads);
            }
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [3, 1, 2],
            null,
            Now,
            CancellationToken.None);

        activeReads.Should().Be(0);
        result.ScheduleComplete.Should().BeFalse();
        result.Seasons.Should().BeEmpty();
        result.Errors.Should().Equal(
            "trakt_id=12345;tmdb_id=1399;stage=season_1_schedule;code=tmdb_unavailable",
            "trakt_id=12345;tmdb_id=1399;stage=season_2_schedule;code=tmdb_parse_error",
            "trakt_id=12345;tmdb_id=1399;stage=season_3_schedule;code=tmdb_not_found");
    }

    [Fact]
    public async Task EnrichAsync_WhenUnexpectedScheduleFailureOccursMidBatch_DrainsAllReadsBeforeThrowing()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2, 3, 4]);
        int activeReads = 0;
        client.SeasonHandler = async (tmdbId, seasonNumber, cancellationToken) =>
        {
            Interlocked.Increment(ref activeReads);
            try
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(seasonNumber == 1 ? 10 : 40),
                    cancellationToken);
                if (seasonNumber == 1)
                {
                    throw new InvalidOperationException("unexpected schedule failure");
                }

                return Season(seasonNumber);
            }
            finally
            {
                Interlocked.Decrement(ref activeReads);
            }
        };
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> action = () => service.EnrichAsync(
            SourceShow(121361),
            [1, 2, 3, 4],
            null,
            Now,
            CancellationToken.None);

        await action.Should().ThrowAsync<InvalidOperationException>();
        activeReads.Should().Be(0);
    }

    [Fact]
    public async Task EnrichAsync_WhenScheduleBatchIsCancelled_DrainsAllReadsBeforeReturningCancellation()
    {
        using CancellationTokenSource source = new();
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2, 3, 4]);
        int activeReads = 0;
        client.SeasonHandler = async (tmdbId, seasonNumber, cancellationToken) =>
        {
            Interlocked.Increment(ref activeReads);
            try
            {
                if (seasonNumber == 1)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), CancellationToken.None);
                    await source.CancelAsync();
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return Season(seasonNumber);
            }
            finally
            {
                Interlocked.Decrement(ref activeReads);
            }
        };
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> action = () => service.EnrichAsync(
            SourceShow(121361),
            [1, 2, 3, 4],
            null,
            Now,
            source.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        activeReads.Should().Be(0);
    }

    [Fact]
    public async Task EnrichAsync_WhenRequiredScheduleFails_DoesNotInventRowsAndReturnsUncertain()
    {
        string secret = "tmdb-season-body-secret";
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1]);
        client.SeasonExceptions[1] = new TmdbParseException(secret);
        client.SeasonProviders[1] = ProviderData([]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            null,
            Now,
            CancellationToken.None);

        result.Seasons.Should().BeEmpty();
        result.ScheduleComplete.Should().BeFalse();
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Uncertain);
        result.Errors.Should().ContainSingle().Which.Should().Be(
            "trakt_id=12345;tmdb_id=1399;stage=season_1_schedule;code=tmdb_parse_error");
        string.Join(Environment.NewLine, result.Errors).Should().NotContain(secret);
    }

    [Fact]
    public async Task EnrichAsync_WhenAnotherSeasonIsAvailable_AvailablePrecedesMissingSchedule()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2]);
        client.SeasonExceptions[1] = new TmdbTvNotFoundException("raw-season-error");
        client.SeasonProviders[1] = ProviderData([]);
        client.SeasonProviders[2] = ProviderData(
            [new TmdbTvProviderOfferDto(119, "Max", "flatrate", null)]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1, 2],
            null,
            Now,
            CancellationToken.None);

        result.ScheduleComplete.Should().BeFalse();
        result.Seasons.Select(season => season.SeasonNumber).Should().Equal(2);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Available);
        result.Errors.Should().ContainSingle().Which.Should().Be(
            "trakt_id=12345;tmdb_id=1399;stage=season_1_schedule;code=tmdb_not_found");
    }

    [Fact]
    public async Task EnrichAsync_WhenEveryUsableSeasonIsConfirmedUnavailable_ReturnsConfirmedUnavailable()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2]);
        client.SeasonProviders[1] = ProviderData([]);
        client.SeasonProviders[2] = ProviderData(
            [new TmdbTvProviderOfferDto(8, "Unowned", "flatrate", null)]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [2, 1],
            null,
            Now,
            CancellationToken.None);

        result.ScheduleComplete.Should().BeTrue();
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.ConfirmedUnavailable);
    }

    [Theory]
    [InlineData(TvProviderState.Unknown)]
    [InlineData(TvProviderState.Stale)]
    public async Task EnrichAsync_WhenNoSeasonAvailableAndEvidenceIsUncertain_ReturnsUncertain(
        TvProviderState uncertainState)
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1, 2]);
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-25),
            [new TvProviderOffer(119, "Old provider", TvProviderCategory.Flatrate, null)]);
        TvShow? previous = uncertainState == TvProviderState.Stale
            ? PreviousShow(prior, Now.AddHours(-1))
            : null;
        client.SeasonProviderExceptions[1] = new TmdbUnavailableException("failure");
        client.SeasonProviders[2] = ProviderData([]);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1, 2],
            previous,
            Now,
            CancellationToken.None);

        result.SeasonAvailability[1].State.Should().Be(uncertainState);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Uncertain);
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshMetadataAuthoritativelyHasNoRegularSeason_ReturnsCompleteEmptySchedule()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: []);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);

        result.ScheduleComplete.Should().BeTrue();
        result.Seasons.Should().BeEmpty();
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Uncertain);
    }

    [Fact]
    public async Task EnrichAsync_WhenTmdbIdentityMissingAndCallerHasNoSeasons_ReturnsIncompleteSchedule()
    {
        FakeTmdbTvMetadataClient client = new();
        TmdbTvEnrichmentService service = CreateService(client);
        TraktShowMetadata source = new(
            new TraktShowIds(12345, 121361, null, "tt0944947"),
            "Source title",
            2011,
            "Source overview",
            "ended");

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            source,
            [],
            null,
            Now,
            CancellationToken.None);

        result.ScheduleComplete.Should().BeFalse();
        result.Seasons.Should().BeEmpty();
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Uncertain);
    }

    [Fact]
    public async Task EnrichAsync_WhenCachedMetadataHasNoAuthoritativeSummariesAndCallerHasNoSeasons_ReturnsIncompleteSchedule()
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability availability = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvShow previous = PreviousShow(availability, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().BeEmpty();
        result.ScheduleComplete.Should().BeFalse();
        result.Seasons.Should().BeEmpty();
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Uncertain);
    }

    [Fact]
    public async Task EnrichmentResult_WhenSchedulesRepeatTmdbSeasonIdentity_RejectsSnapshot()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: []);
        TmdbTvEnrichmentService service = CreateService(client);
        TmdbTvEnrichmentResult valid = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);
        TmdbTvSeasonDto seasonOne = Season(1);
        TmdbTvSeasonDto seasonTwo = new(
            seasonOne.TmdbId,
            2,
            [new TmdbTvEpisodeDto(7002, 2, 1, null, null)]);

        Action action = () => _ = valid with
        {
            Seasons = [seasonOne, seasonTwo]
        };

        action.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task EnrichmentResult_WhenEpisodesRepeatTmdbIdentityAcrossSeasons_RejectsSnapshot()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: []);
        TmdbTvEnrichmentService service = CreateService(client);
        TmdbTvEnrichmentResult valid = await service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            CancellationToken.None);
        TmdbTvSeasonDto seasonOne = new(
            3001,
            1,
            [new TmdbTvEpisodeDto(7001, 1, 1, null, null)]);
        TmdbTvSeasonDto seasonTwo = new(
            3002,
            2,
            [new TmdbTvEpisodeDto(7001, 2, 1, null, null)]);

        Action action = () => _ = valid with
        {
            Seasons = [seasonOne, seasonTwo]
        };

        action.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task EnrichAsync_WhenCallerCancelsScheduleRead_PropagatesCancellation()
    {
        using CancellationTokenSource source = new();
        source.Cancel();
        OperationCanceledException cancellation = new(source.Token);
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            regularSeasonNumbers: [1]);
        client.SeasonExceptions[1] = cancellation;
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> action = () => service.EnrichAsync(
            SourceShow(121361),
            [1],
            null,
            Now,
            source.Token);

        OperationCanceledException thrown = (await action.Should()
            .ThrowAsync<OperationCanceledException>())
            .Which;
        thrown.Should().BeSameAs(cancellation);
    }

    [Fact]
    public async Task EnrichAsync_WhenCallerCancelsProviderRead_DoesNotFallbackOrRecordError()
    {
        using CancellationTokenSource source = new();
        source.Cancel();
        OperationCanceledException cancellation = new(source.Token);
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviderException = cancellation;
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> action = () => service.EnrichAsync(
            SourceShow(121361),
            [],
            null,
            Now,
            source.Token);

        OperationCanceledException thrown = (await action.Should()
            .ThrowAsync<OperationCanceledException>())
            .Which;
        thrown.Should().BeSameAs(cancellation);
    }

    [Fact]
    public async Task EnrichAsync_WhenPreviousMetadataAndProvidersFresh_DoesNotRefreshAndSnapshotsResults()
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [new TvProviderOffer(119, "Prior", TvProviderCategory.Flatrate, null)]);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);
        List<int> seasons = [1];

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            seasons,
            previous,
            Now,
            CancellationToken.None);
        seasons.Add(2);

        client.MetadataRequests.Should().BeEmpty();
        client.ShowProviderRequests.Should().BeEmpty();
        client.SeasonRequests.Should().BeEmpty();
        client.ScheduleRequests.Should().BeEquivalentTo([(1399, 1)]);
        result.Title.Should().Be(previous.Title);
        result.MetadataFetchedAt.Should().Be(previous.MetadataFetchedAt);
        result.Availability.Should().Be(prior);
        result.Seasons.Select(season => season.SeasonNumber).Should().Equal(1);
        result.ScheduleComplete.Should().BeTrue();
        result.SeasonAvailability.Keys.Should().Equal(1);
        Action mutate = () => ((IDictionary<int, TvProviderAvailability>)result.SeasonAvailability)
            .Add(2, prior);
        mutate.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshCachedShowHadOnlyOwnedRentAndBuy_NormalizesToConfirmedUnavailable()
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability cached = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [
                new TvProviderOffer(119, "Owned rent", TvProviderCategory.Rent, "/rent.jpg"),
                new TvProviderOffer(1899, "Owned buy", TvProviderCategory.Buy, "/buy.jpg"),
                new TvProviderOffer(8, "Unowned streaming", TvProviderCategory.Flatrate, "/other.jpg")
            ]);
        TvShow previous = PreviousShow(cached, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.ShowProviderRequests.Should().BeEmpty();
        result.Availability.Should().Be(cached with
        {
            State = TvProviderState.ConfirmedUnavailable
        });
        result.Availability.Offers.Should().Equal(cached.Offers);
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshCachedSeasonWasAvailableFromRentAndBuy_NormalizesAggregateToConfirmedUnavailable()
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability showAvailability = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvProviderAvailability cachedSeason = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [
                new TvProviderOffer(119, "Owned rent", TvProviderCategory.Rent, "/rent.jpg"),
                new TvProviderOffer(1899, "Owned buy", TvProviderCategory.Buy, "/buy.jpg")
            ]);
        TvShow previous = PreviousShow(
            showAvailability,
            Now.AddHours(-1),
            cachedSeason);
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            previous,
            Now,
            CancellationToken.None);

        client.SeasonRequests.Should().BeEmpty();
        result.SeasonAvailability[1].Should().Be(cachedSeason with
        {
            State = TvProviderState.ConfirmedUnavailable
        });
        result.SeasonAvailability[1].Offers.Should().Equal(cachedSeason.Offers);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.ConfirmedUnavailable);
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshCachedAvailabilityHasStreamingAndRent_RetainsAvailableStateAndOffers()
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability cached = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [
                new TvProviderOffer(119, "Owned streaming", TvProviderCategory.Flatrate, "/stream.jpg"),
                new TvProviderOffer(1899, "Owned rent", TvProviderCategory.Rent, "/rent.jpg")
            ]);
        TvShow previous = PreviousShow(cached, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(cached);
        result.SeasonAvailability[1].Should().Be(cached);
        result.Availability.Offers.Should().Equal(cached.Offers);
        result.SeasonAvailability[1].Offers.Should().Equal(cached.Offers);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Available);
    }

    [Theory]
    [InlineData(TvProviderState.Unknown)]
    [InlineData(TvProviderState.Stale)]
    public async Task EnrichAsync_WhenFreshCachedAvailabilityIsUncertain_DoesNotUpgradeFromOffers(
        TvProviderState state)
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability cached = Availability(
            state,
            Now.AddHours(-1),
            [new TvProviderOffer(
                119,
                "Owned streaming",
                TvProviderCategory.Flatrate,
                "/stream.jpg")]);
        TvShow previous = PreviousShow(cached, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.State.Should().Be(state);
        result.SeasonAvailability[1].State.Should().Be(state);
        result.AnyRegularSeasonAvailability.Should().Be(
            TvAnyRegularSeasonAvailabilityState.Uncertain);
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshPriorTvdbDiffersFromCurrentTraktTvdb_RefreshesIdentity()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        TvProviderAvailability prior = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(999999),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().Equal(1399);
        result.IdentityStatus.Should().Be(TvIdentityStatus.Conflict);
        result.TvdbId.Should().Be(999999);
        result.Errors.Should().ContainSingle().Which.Should().Contain("code=tvdb_conflict");
    }

    [Theory]
    [InlineData(TvIdentityStatus.Conflict, 999999, 999999, "tvdb_conflict")]
    [InlineData(TvIdentityStatus.Missing, null, null, "tvdb_missing")]
    public async Task EnrichAsync_WhenUnresolvedIdentityCacheIsReusable_RetainsStableIdentityError(
        TvIdentityStatus priorStatus,
        int? previousTvdbId,
        int? currentTvdbId,
        string expectedCode)
    {
        FakeTmdbTvMetadataClient client = new();
        TvProviderAvailability prior = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1)) with
        {
            TvdbId = previousTvdbId,
            IdentityStatus = priorStatus
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(currentTvdbId),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().BeEmpty();
        result.IdentityStatus.Should().Be(priorStatus);
        result.Errors.Should().ContainSingle().Which.Should().Be(
            $"trakt_id=12345;tmdb_id=1399;stage=identity;code={expectedCode}");
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshPriorIsLegacyUnresolved_RefreshesExactIdentity()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        TvProviderAvailability prior = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1)) with
        {
            IdentityStatus = TvIdentityStatus.LegacyUnresolved
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().Equal(1399);
        result.IdentityStatus.Should().Be(TvIdentityStatus.Verified);
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshPriorMissingHasPositiveTraktTvdb_RepairsIdentity()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(null);
        TvProviderAvailability prior = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1)) with
        {
            IdentityStatus = TvIdentityStatus.Missing
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().Equal(1399);
        result.IdentityStatus.Should().Be(TvIdentityStatus.Verified);
        result.TvdbId.Should().Be(121361);
        result.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData(TvIdentityStatus.Conflict)]
    [InlineData(TvIdentityStatus.Missing)]
    public async Task EnrichAsync_WhenCurrentTraktTvdbIsRemovedFromUnresolvedFreshPrior_RefreshesIdentity(
        TvIdentityStatus priorStatus)
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        TvProviderAvailability prior = Availability(
            TvProviderState.ConfirmedUnavailable,
            Now.AddHours(-1),
            []);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1)) with
        {
            TvdbId = 999999,
            IdentityStatus = priorStatus
        };
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(null),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().Equal(1399);
        result.IdentityStatus.Should().Be(TvIdentityStatus.Verified);
        result.TvdbId.Should().Be(121361);
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenTmdbIdentityChanges_DoesNotReuseOldShowOrSeasonAvailability()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(
            121361,
            1400,
            [1]);
        client.ShowProviders = ProviderData(
            [new TmdbTvProviderOfferDto(8, "Unowned", "flatrate", null)]);
        client.SeasonProviders[1] = ProviderData(
            [new TmdbTvProviderOfferDto(119, "New identity provider", "flatrate", null)]);
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [new TvProviderOffer(119, "Old identity provider", TvProviderCategory.Flatrate, null)]);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);
        TraktShowMetadata changed = new(
            new TraktShowIds(12345, 121361, 1400, "tt0944947"),
            "Source title",
            2011,
            "Source overview",
            "ended");

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            changed,
            [1],
            previous,
            Now,
            CancellationToken.None);

        client.ShowProviderRequests.Should().Equal(1400);
        client.SeasonRequests.Should().Equal((1400, 1));
        result.Availability.State.Should().Be(TvProviderState.ConfirmedUnavailable);
        result.SeasonAvailability[1].Offers.Should().ContainSingle()
            .Which.ProviderName.Should().Be("New identity provider");
    }

    [Fact]
    public async Task EnrichAsync_WhenFreshPriorRegionDiffers_RefreshesShowAndSeasonForPoland()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.SeasonProviders[1] = ProviderData([]);
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [new TvProviderOffer(119, "Foreign claim", TvProviderCategory.Flatrate, null)],
            "DE");
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            previous,
            Now,
            CancellationToken.None);

        client.ShowProviderRequests.Should().Equal(1399);
        client.SeasonRequests.Should().Equal((1399, 1));
        result.Availability.Region.Should().Be("PL");
        result.SeasonAvailability[1].Region.Should().Be("PL");
        result.Availability.Offers.Should().BeEmpty();
        result.SeasonAvailability[1].Offers.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenExpiredForeignRegionRefreshFails_ReturnsPolandUnknown()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        client.ShowProviderException = new TmdbUnavailableException("failure");
        client.SeasonProviderExceptions[1] = new TmdbUnavailableException("failure");
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-25),
            [new TvProviderOffer(119, "Foreign claim", TvProviderCategory.Flatrate, null)],
            "DE");
        TvShow previous = PreviousShow(prior, Now.AddHours(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [1],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
        result.SeasonAvailability[1].Should().Be(TvProviderAvailability.Unknown("PL"));
        result.Errors.Should().HaveCount(2);
    }

    [Fact]
    public async Task EnrichAsync_WhenMetadataRefreshIsDue_UsesExactTmdbIdentityAndArtwork()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        TvShow previous = PreviousShow(
            Availability(TvProviderState.ConfirmedUnavailable, Now.AddHours(-1), []),
            Now.AddDays(-1));
        TmdbTvEnrichmentService service = CreateService(client);

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            SourceShow(121361),
            [],
            previous,
            Now,
            CancellationToken.None);

        client.MetadataRequests.Should().Equal(1399);
        result.Title.Should().Be("Game of Thrones");
        result.Year.Should().Be(2011);
        result.Overview.Should().Be("Overview");
        result.PosterUrl.Should().Be("https://image.example/poster.jpg");
        result.BackdropUrl.Should().Be("https://image.example/backdrop.jpg");
        result.MetadataFetchedAt.Should().Be(Now);
    }

    [Fact]
    public async Task EnrichAsync_WhenRequiredMetadataRefreshFails_PropagatesTypedFailure()
    {
        TmdbUnavailableException failure = new("fixed dependency error");
        FakeTmdbTvMetadataClient client = new()
        {
            MetadataException = failure
        };
        TvShow previous = PreviousShow(
            Availability(TvProviderState.Available, Now.AddHours(-1), []),
            Now.AddDays(-2));
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> action = () => service.EnrichAsync(
            SourceShow(121361),
            [1],
            previous,
            Now,
            CancellationToken.None);

        TmdbUnavailableException thrown = (await action.Should()
            .ThrowAsync<TmdbUnavailableException>())
            .Which;
        thrown.Should().BeSameAs(failure);
        client.ShowProviderRequests.Should().BeEmpty();
        client.SeasonRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenTmdbIdentityInvalid_StaysVisibleWithMissingIdentityAndNoNetworkCall()
    {
        FakeTmdbTvMetadataClient client = new();
        TmdbTvEnrichmentService service = CreateService(client);
        TraktShowMetadata source = new(
            new TraktShowIds(12345, null, null, "tt0944947"),
            "Source title",
            2011,
            "Source overview",
            "ended");

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            source,
            [],
            null,
            Now,
            CancellationToken.None);

        result.Title.Should().Be("Source title");
        result.IdentityStatus.Should().Be(TvIdentityStatus.Missing);
        result.TmdbId.Should().BeNull();
        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
        client.MetadataRequests.Should().BeEmpty();
        result.Errors.Should().ContainSingle().Which.Should().Contain("code=tmdb_missing");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnrichAsync_WhenTmdbIdMissingButTraktTvdbIsPositive_UsesVerifiedSourceIdentity(
        bool useFreshPrior)
    {
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [new TvProviderOffer(119, "Old claim", TvProviderCategory.Flatrate, null)]);
        TvShow? previous = useFreshPrior
            ? PreviousShow(prior, Now.AddHours(-1)) with { TmdbId = null }
            : null;
        FakeTmdbTvMetadataClient client = new();
        TmdbTvEnrichmentService service = CreateService(client);
        TraktShowMetadata source = new(
            new TraktShowIds(12345, 121361, null, "tt0944947"),
            "Source title",
            2011,
            "Source overview",
            "ended");

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            source,
            [],
            previous,
            Now,
            CancellationToken.None);

        result.IdentityStatus.Should().Be(TvIdentityStatus.Verified);
        result.TvdbId.Should().Be(121361);
        result.TmdbId.Should().BeNull();
        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
        result.Errors.Should().ContainSingle().Which.Should().Be(
            "trakt_id=12345;tmdb_id=missing;stage=identity;code=tmdb_missing");
        client.MetadataRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WithoutPositiveTmdbIdentity_DoesNotReusePriorProviderClaims()
    {
        TvProviderAvailability prior = Availability(
            TvProviderState.Available,
            Now.AddHours(-1),
            [new TvProviderOffer(119, "Old claim", TvProviderCategory.Flatrate, null)]);
        TvShow previous = PreviousShow(prior, Now.AddHours(-1)) with
        {
            TmdbId = null,
            TvdbId = null,
            IdentityStatus = TvIdentityStatus.Missing
        };
        FakeTmdbTvMetadataClient client = new();
        TmdbTvEnrichmentService service = CreateService(client);
        TraktShowMetadata source = new(
            new TraktShowIds(12345, null, null, "tt0944947"),
            "Source title",
            2011,
            "Source overview",
            "ended");

        TmdbTvEnrichmentResult result = await service.EnrichAsync(
            source,
            [1],
            previous,
            Now,
            CancellationToken.None);

        result.Availability.Should().Be(TvProviderAvailability.Unknown("PL"));
        result.SeasonAvailability[1].Should().Be(TvProviderAvailability.Unknown("PL"));
        client.ShowProviderRequests.Should().BeEmpty();
        client.SeasonRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_RejectsDuplicateOrNonPositiveSeasonNumbersBeforeSideEffects()
    {
        FakeTmdbTvMetadataClient client = CreateSuccessfulClient(121361);
        TmdbTvEnrichmentService service = CreateService(client);

        Func<Task> duplicate = () => service.EnrichAsync(
            SourceShow(121361),
            [1, 1],
            null,
            Now,
            CancellationToken.None);
        Func<Task> nonPositive = () => service.EnrichAsync(
            SourceShow(121361),
            [0],
            null,
            Now,
            CancellationToken.None);

        await duplicate.Should().ThrowAsync<ArgumentException>();
        await nonPositive.Should().ThrowAsync<ArgumentException>();
        client.MetadataRequests.Should().BeEmpty();
    }

    [Fact]
    public void ProviderDto_WhenCombinationImpossible_RejectsBeforeUse()
    {
        Action missingWithOffers = () => _ = new TmdbTvProviderDataDto(
            "PL",
            TmdbProviderRegionPresence.Missing,
            Now,
            "https://should-not-exist",
            [new TmdbTvProviderOfferDto(119, "Max", "flatrate", null)]);
        Action nonUtc = () => _ = new TmdbTvProviderDataDto(
            "PL",
            TmdbProviderRegionPresence.Present,
            DateTimeOffset.Parse("2026-07-18T14:00:00+02:00"),
            null,
            []);
        Action invalidCategory = () => _ = new TmdbTvProviderOfferDto(
            119,
            "Max",
            "subscription",
            null);

        missingWithOffers.Should().Throw<ArgumentException>();
        nonUtc.Should().Throw<ArgumentException>();
        invalidCategory.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EnrichmentSettings_SnapshotStablePositiveProviderIdsAndRejectInvalidConfiguration()
    {
        List<int> providerIds = [119, 1899, 1773];
        TmdbEnrichmentSettings settings = new(
            "PL",
            providerIds,
            TimeSpan.FromDays(1),
            TimeSpan.FromHours(24));
        providerIds.Add(8);

        settings.OwnedProviderIds.Should().Equal(119, 1899, 1773);
        Action mutate = () => ((IList<int>)settings.OwnedProviderIds).Add(8);
        Action duplicate = () => _ = new TmdbEnrichmentSettings(
            "PL",
            [119, 119],
            TimeSpan.FromDays(1),
            TimeSpan.FromHours(24));
        Action invalidRegion = () => _ = new TmdbEnrichmentSettings(
            "pl",
            [119],
            TimeSpan.FromDays(1),
            TimeSpan.FromHours(24));

        mutate.Should().Throw<NotSupportedException>();
        duplicate.Should().Throw<ArgumentException>();
        invalidRegion.Should().Throw<ArgumentException>();
    }

    private static TmdbTvEnrichmentService CreateService(ITmdbTvMetadataClient client)
    {
        return new TmdbTvEnrichmentService(
            client,
            new TmdbEnrichmentSettings(
                "PL",
                [119, 1899, 1773],
                TimeSpan.FromDays(1),
                TimeSpan.FromHours(24)));
    }

    private static FakeTmdbTvMetadataClient CreateSuccessfulClient(
        int? externalTvdbId,
        int tmdbId = 1399,
        IReadOnlyList<int>? regularSeasonNumbers = null)
    {
        return new FakeTmdbTvMetadataClient
        {
            Metadata = new TmdbTvMetadataDto(
                tmdbId,
                "Game of Thrones",
                "Game of Thrones",
                "Overview",
                "2011-04-17",
                "Ended",
                "/poster.jpg",
                "/backdrop.jpg",
                "https://image.example/poster.jpg",
                "https://image.example/backdrop.jpg",
                ["Drama"],
                "en",
                8.5,
                25000,
                new TmdbTvExternalIdsDto("tt0944947", externalTvdbId),
                (regularSeasonNumbers ?? [])
                    .Select(seasonNumber => new TmdbTvSeasonSummaryDto(
                        3000 + seasonNumber,
                        seasonNumber))
                    .ToArray()),
            ShowProviders = ProviderData([])
        };
    }

    private static TraktShowMetadata SourceShow(int? tvdbId)
    {
        return new TraktShowMetadata(
            new TraktShowIds(12345, tvdbId, 1399, "tt0944947"),
            "Source title",
            2011,
            "Source overview",
            "ended");
    }

    private static TmdbTvProviderDataDto ProviderData(
        IReadOnlyList<TmdbTvProviderOfferDto> offers)
    {
        return new TmdbTvProviderDataDto(
            "PL",
            TmdbProviderRegionPresence.Present,
            Now,
            "https://tmdb.example/watch",
            offers);
    }

    private static TmdbTvSeasonDto Season(int seasonNumber)
    {
        return new TmdbTvSeasonDto(
            3000 + seasonNumber,
            seasonNumber,
            [
                new TmdbTvEpisodeDto(
                    6000 + seasonNumber,
                    seasonNumber,
                    1,
                    $"Season {seasonNumber} premiere",
                    new DateOnly(2020 + seasonNumber, 1, 1))
            ]);
    }

    private static TvProviderAvailability Availability(
        TvProviderState state,
        DateTimeOffset fetchedAt,
        IReadOnlyList<TvProviderOffer> offers,
        string region = "PL")
    {
        return new TvProviderAvailability(
            state,
            region,
            fetchedAt,
            "https://prior.example/watch",
            offers);
    }

    private static TvShow PreviousShow(
        TvProviderAvailability availability,
        DateTimeOffset metadataFetchedAt,
        TvProviderAvailability? seasonAvailability = null)
    {
        return new TvShow(
            "tv-trakt-12345",
            12345,
            121361,
            1399,
            "tt0944947",
            TvIdentityStatus.Verified,
            "Prior title",
            2011,
            "Prior overview",
            "https://prior.example/poster.jpg",
            "https://prior.example/backdrop.jpg",
            "ended",
            true,
            1,
            0,
            null,
            null,
            [
                new TvSeasonProgress(
                    1,
                    1,
                    0,
                    false,
                    seasonAvailability ?? availability,
                    [])
            ],
            [],
            availability,
            TvLifecycleState.Active,
            "added",
            1,
            0,
            Now.AddDays(-10),
            Now.AddHours(-1),
            metadataFetchedAt,
            "tv-20260718110000000-11111111111111111111111111111111",
            null);
    }

    private sealed class FakeTmdbTvMetadataClient : ITmdbTvMetadataClient
    {
        public TmdbTvMetadataDto? Metadata { get; init; }

        public Exception? MetadataException { get; init; }

        public TmdbTvProviderDataDto? ShowProviders { get; set; }

        public Exception? ShowProviderException { get; set; }

        public Dictionary<int, TmdbTvProviderDataDto> SeasonProviders { get; } = [];

        public Dictionary<int, Exception> SeasonProviderExceptions { get; } = [];

        public Dictionary<int, Exception> SeasonExceptions { get; } = [];

        public Func<int, int, CancellationToken, Task<TmdbTvSeasonDto>>? SeasonHandler { get; set; }

        public List<int> MetadataRequests { get; } = [];

        public List<int> ShowProviderRequests { get; } = [];

        public List<(int TmdbId, int SeasonNumber)> SeasonRequests { get; } = [];

        public ConcurrentQueue<(int TmdbId, int SeasonNumber)> ScheduleRequests { get; } = [];

        public Task<TmdbTvMetadataDto> GetTvMetadataAsync(
            int tmdbId,
            CancellationToken cancellationToken)
        {
            MetadataRequests.Add(tmdbId);
            if (MetadataException is not null)
            {
                return Task.FromException<TmdbTvMetadataDto>(MetadataException);
            }

            return Task.FromResult(Metadata!);
        }

        public Task<TmdbTvProviderDataDto> GetTvProvidersAsync(
            int tmdbId,
            CancellationToken cancellationToken)
        {
            ShowProviderRequests.Add(tmdbId);
            if (ShowProviderException is not null)
            {
                return Task.FromException<TmdbTvProviderDataDto>(ShowProviderException);
            }

            return Task.FromResult(ShowProviders!);
        }

        public Task<TmdbTvProviderDataDto> GetSeasonProvidersAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken)
        {
            SeasonRequests.Add((tmdbId, seasonNumber));
            if (SeasonProviderExceptions.TryGetValue(seasonNumber, out Exception? exception))
            {
                return Task.FromException<TmdbTvProviderDataDto>(exception);
            }

            return Task.FromResult(SeasonProviders.TryGetValue(seasonNumber, out TmdbTvProviderDataDto? data)
                ? data
                : ProviderData([]));
        }

        public Task<TmdbTvSeasonDto> GetSeasonAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken)
        {
            ScheduleRequests.Enqueue((tmdbId, seasonNumber));
            if (SeasonExceptions.TryGetValue(seasonNumber, out Exception? exception))
            {
                return Task.FromException<TmdbTvSeasonDto>(exception);
            }

            return SeasonHandler is null
                ? Task.FromResult(Season(seasonNumber))
                : SeasonHandler(tmdbId, seasonNumber, cancellationToken);
        }

        public Task<TmdbWatchProviderCatalogDto> GetProviderCatalogAsync(
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<TmdbWatchProviderRegionsDto> GetProviderRegionsAsync(
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }
}
