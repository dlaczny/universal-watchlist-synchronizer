using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class ScrobTvClientTests
{
    private const string ApiKey = "scrob-test-api-key";
    private const int ListId = 42;

    [Fact]
    public async Task GetWatchlistAsync_PrivateConfiguredList_SendsApiKeyAndReturnsOnlySeries()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(PrivateListJson(
            ListId,
            seriesIds: [123],
            movieIds: [456])));
        TrackingScrobHttpClientFactory factory = new(handler);
        ScrobTvClient client = CreateClient(factory);

        ScrobWatchlistRead watchlist = await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        watchlist.ListId.Should().Be(ListId);
        watchlist.UpdatedAt.Should().Be(
            new DateTimeOffset(2026, 8, 5, 20, 0, 0, TimeSpan.Zero));
        watchlist.ItemCount.Should().Be(2);
        watchlist.Shows.Should().Equal(new ScrobWatchlistShow(123));
        RecordedScrobRequest request = handler.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Get);
        request.PathAndQuery.Should().Be("/lists/42");
        request.ApiKey.Should().Be(ApiKey);
        request.Authorization.Should().BeNull();
    }

    [Fact]
    public async Task GetWatchlistAsync_AllRecognizedNonSeriesTypes_AreIgnored()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(PrivateListWithMediaTypesJson(
            (123, "series"),
            (456, "movie"),
            (789, "episode"),
            (987, "person"))));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        ScrobWatchlistRead watchlist = await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        watchlist.ItemCount.Should().Be(4);
        watchlist.Shows.Should().Equal(new ScrobWatchlistShow(123));
    }

    [Fact]
    public async Task GetWatchlistAsync_UnknownMediaType_RejectsResponse()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(
            PrivateListWithMediaTypesJson((123, "collection"))));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Theory]
    [MemberData(nameof(MalformedListResponses))]
    public async Task GetWatchlistAsync_IncompleteOrUntrustedList_RejectsResponse(string responseBody)
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(responseBody));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        ScrobSourceMalformedException exception = (await action.Should()
            .ThrowAsync<ScrobSourceMalformedException>())
            .Which;
        AssertRedacted(exception);
    }

    [Theory]
    [MemberData(nameof(InvalidOwnershipEvidenceResponses))]
    public async Task GetWatchlistAsync_MissingOrInvalidOwnershipEvidence_RejectsResponse(
        string responseBody)
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(responseBody));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Fact]
    public async Task GetWatchlistAsync_MalformedSecretBearingBody_RedactsBodyAndCredential()
    {
        const string privateBodyMarker = "private-title-that-must-not-escape";
        string responseBody = $$"""{"api_key":"{{ApiKey}}","title":"{{privateBodyMarker}}"}""";
        RecordingScrobHandler handler = new(_ => JsonResponse(responseBody));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        ScrobSourceMalformedException exception = (await action.Should()
            .ThrowAsync<ScrobSourceMalformedException>())
            .Which;
        exception.ToString().Should().NotContain(ApiKey);
        exception.ToString().Should().NotContain(privateBodyMarker);
        AssertRedacted(exception);
    }

    [Fact]
    public async Task GetWatchlistAsync_ListIdDiffersFromConfiguredList_RejectsBeforeRequest()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(PrivateListJson(99, [123], [])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetWatchlistAsync(
            99,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceSnapshotRejectedException>();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GetCompletedHistoryPageAsync_UsesExactEpisodePaginationRoute()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            page: 2,
            pageSize: 100,
            totalResults: 101,
            totalPages: 2,
            events:
            [
                HistoryEventJson(
                    eventId: 101,
                    tmdbId: 700,
                    seasonNumber: 3,
                    episodeNumber: 4,
                    watchedAt: "2026-08-05T20:30:00")
            ])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        ScrobHistoryPage page = await client.GetCompletedHistoryPageAsync(
            2,
            100,
            CancellationToken.None);

        page.Page.Should().Be(2);
        page.PageSize.Should().Be(100);
        page.TotalResults.Should().Be(101);
        page.TotalPages.Should().Be(2);
        page.Items.Should().Equal(new ScrobCompletedHistoryEvent(
            101,
            700,
            3,
            4,
            new DateTimeOffset(2026, 8, 5, 20, 30, 0, TimeSpan.Zero)));
        handler.Requests.Should().ContainSingle()
            .Which.PathAndQuery.Should()
            .Be("/history?page=2&page_size=100&type=episode");
    }

    [Fact]
    public async Task GetCompletedHistoryPageAsync_NullTimestampAndSpecial_ArePreservedForCollector()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            page: 1,
            pageSize: 100,
            totalResults: 2,
            totalPages: 1,
            events:
            [
                HistoryEventJson(1, 700, 0, 1, null),
                HistoryEventJson(2, 700, 1, 1, null)
            ])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        ScrobHistoryPage page = await client.GetCompletedHistoryPageAsync(
            1,
            100,
            CancellationToken.None);

        page.Items.Should().HaveCount(2);
        page.Items.Should().OnlyContain(item => item.WatchedAt == null);
        page.Items[0].SeasonNumber.Should().Be(0);
    }

    [Theory]
    [InlineData(2, 100, 100, 1)]
    [InlineData(1, 50, 100, 1)]
    [InlineData(1, 100, 101, 1)]
    public async Task GetCompletedHistoryPageAsync_PageOrTotalShapeDrifts_RejectsResponse(
        int responsePage,
        int responsePageSize,
        int totalResults,
        int totalPages)
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            responsePage,
            responsePageSize,
            totalResults,
            totalPages,
            [])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetCompletedHistoryPageAsync(
            1,
            100,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Fact]
    public async Task GetCompletedHistoryPageAsync_AdvertisedItemsBeyondConfiguredBound_RejectsResponse()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            page: 1,
            pageSize: 100,
            totalResults: 201,
            totalPages: 3,
            events: [])));
        ScrobTvClient client = CreateClient(
            new TrackingScrobHttpClientFactory(handler),
            maximumHistoryPages: 2,
            maximumHistoryItems: 200);

        Func<Task> action = async () => await client.GetCompletedHistoryPageAsync(
            1,
            100,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetCompletedHistoryPageAsync_NonpositiveSourceEventId_RejectsResponse(
        int sourceEventId)
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            page: 1,
            pageSize: 100,
            totalResults: 1,
            totalPages: 1,
            events: [HistoryEventJson(sourceEventId, 700, 1, 1, null)])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetCompletedHistoryPageAsync(
            1,
            100,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Fact]
    public async Task GetCompletedHistoryPageAsync_MissingSourceEventId_RejectsResponse()
    {
        string historyEvent = HistoryEventJson(7, 700, 1, 1, null)
            .Replace("\"id\": 7,", string.Empty);
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            page: 1,
            pageSize: 100,
            totalResults: 1,
            totalPages: 1,
            events: [historyEvent])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetCompletedHistoryPageAsync(
            1,
            100,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Fact]
    public async Task GetCompletedHistoryPageAsync_DuplicateSourceEventId_RejectsResponse()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(HistoryJson(
            page: 1,
            pageSize: 100,
            totalResults: 2,
            totalPages: 1,
            events:
            [
                HistoryEventJson(7, 700, 1, 1, null),
                HistoryEventJson(7, 700, 1, 2, null)
            ])));
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetCompletedHistoryPageAsync(
            1,
            100,
            CancellationToken.None);

        await action.Should().ThrowAsync<ScrobSourceMalformedException>();
    }

    [Fact]
    public async Task GetNextUpAsync_UsesCompleteNextUpRouteAndNeverContinueWatching()
    {
        RecordingScrobHandler handler = new(request =>
        {
            request.PathAndQuery.Should().NotContain("continue-watching");
            return JsonResponse(NextUpJson(
                NextUpItemJson(700, 9001, 3, 4)));
        });
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        IReadOnlyList<ScrobNextUpShow> nextUp = await client.GetNextUpAsync(
            CancellationToken.None);

        nextUp.Should().Equal(new ScrobNextUpShow(700, 9001, 3, 4));
        handler.Requests.Should().ContainSingle()
            .Which.PathAndQuery.Should()
            .Be("/history/next-up?include_hidden=true");
    }

    [Fact]
    public async Task GetFingerprintAsync_DifferentSourceEventId_ChangesHistoryHead()
    {
        Queue<HttpResponseMessage> firstResponses = new(
        [
            JsonResponse(PrivateListJson(ListId, [123], [], seriesTitle: "Private title A")),
            JsonResponse(HistoryJson(
                1,
                100,
                1,
                1,
                [HistoryEventJson(1, 123, 1, 2, "2026-08-05T20:30:00")])),
            JsonResponse(NextUpJson(NextUpItemJson(123, 9001, 1, 3, "Next title A")))
        ]);
        Queue<HttpResponseMessage> secondResponses = new(
        [
            JsonResponse(PrivateListJson(ListId, [123], [], seriesTitle: "Private title B")),
            JsonResponse(HistoryJson(
                1,
                100,
                1,
                1,
                [HistoryEventJson(99, 123, 1, 2, "2026-08-05T20:30:00")])),
            JsonResponse(NextUpJson(NextUpItemJson(123, 9001, 1, 3, "Next title B")))
        ]);
        ScrobTvClient firstClient = CreateClient(new TrackingScrobHttpClientFactory(
            new RecordingScrobHandler(_ => firstResponses.Dequeue())));
        ScrobTvClient secondClient = CreateClient(new TrackingScrobHttpClientFactory(
            new RecordingScrobHandler(_ => secondResponses.Dequeue())));

        ScrobTvSourceFingerprint first = await firstClient.GetFingerprintAsync(
            ListId,
            CancellationToken.None);
        ScrobTvSourceFingerprint second = await secondClient.GetFingerprintAsync(
            ListId,
            CancellationToken.None);

        first.Should().NotBe(second);
        first.ListMembershipHash.Should().Be(second.ListMembershipHash);
        first.NextUpIdentityHash.Should().Be(second.NextUpIdentityHash);
        first.NewestCompletedEvent!.SourceEventId.Should().Be(1);
        second.NewestCompletedEvent!.SourceEventId.Should().Be(99);
        ScrobCompletedHistoryEvent normalizedFirst =
            first.NewestCompletedEvent with { SourceEventId = 99 };
        normalizedFirst.Should().Be(second.NewestCompletedEvent);
        first.ListMembershipHash.Should().MatchRegex("^[0-9a-f]{64}$");
        first.NextUpIdentityHash.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public async Task GetFingerprintAsync_NewestHistoryWithoutTimestamp_FailsClosed()
    {
        Queue<HttpResponseMessage> firstResponses = new(
        [
            JsonResponse(PrivateListJson(ListId, [123], [])),
            JsonResponse(HistoryJson(
                1,
                100,
                1,
                1,
                [HistoryEventJson(7, 123, 1, 2, null)])),
            JsonResponse(NextUpJson())
        ]);
        Queue<HttpResponseMessage> secondResponses = new(
        [
            JsonResponse(PrivateListJson(ListId, [123], [])),
            JsonResponse(HistoryJson(
                1,
                100,
                1,
                1,
                [HistoryEventJson(7, 123, 1, 2, "2026-08-05T20:30:00")])),
            JsonResponse(NextUpJson())
        ]);
        ScrobTvClient firstClient = CreateClient(new TrackingScrobHttpClientFactory(
            new RecordingScrobHandler(_ => firstResponses.Dequeue())));
        ScrobTvClient secondClient = CreateClient(new TrackingScrobHttpClientFactory(
            new RecordingScrobHandler(_ => secondResponses.Dequeue())));

        Func<Task> invalid = () => firstClient.GetFingerprintAsync(
            ListId,
            CancellationToken.None);
        ScrobTvSourceFingerprint second = await secondClient.GetFingerprintAsync(
            ListId,
            CancellationToken.None);

        await invalid.Should().ThrowAsync<ScrobSourceMalformedException>();
        second.NewestCompletedEvent!.WatchedAt.Should()
            .Be(new DateTimeOffset(2026, 8, 5, 20, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Read_NonJsonSuccessContent_RejectsWithoutLeakingBody()
    {
        RecordingScrobHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("private plain-text body", Encoding.UTF8, "text/plain")
        });
        ScrobTvClient client = CreateClient(new TrackingScrobHttpClientFactory(handler));

        Func<Task> action = async () => await client.GetWatchlistAsync(
            ListId,
            CancellationToken.None);

        ScrobSourceMalformedException exception = (await action.Should()
            .ThrowAsync<ScrobSourceMalformedException>())
            .Which;
        exception.ToString().Should().NotContain("private plain-text body");
    }

    [Fact]
    public async Task Read_UsesFiniteConfiguredTimeout()
    {
        RecordingScrobHandler handler = new(_ => JsonResponse(PrivateListJson(ListId, [], [])));
        TrackingScrobHttpClientFactory factory = new(handler);
        ScrobTvClient client = CreateClient(factory, httpTimeout: TimeSpan.FromSeconds(17));

        await client.GetWatchlistAsync(ListId, CancellationToken.None);

        factory.CreatedClients.Should().ContainSingle()
            .Which.Timeout.Should().Be(TimeSpan.FromSeconds(17));
    }

    [Fact]
    public void ScrobOptions_Constructor_UsesApprovedSafeDefaults()
    {
        ScrobOptions options = new();

        ScrobOptions.SectionName.Should().Be("Scrob");
        options.AllowPrivateLanHttp.Should().BeFalse();
        options.SourcePollInterval.Should().Be(TimeSpan.FromMinutes(5));
        options.FullSyncInterval.Should().Be(TimeSpan.FromHours(6));
        options.HistoryPageSize.Should().Be(100);
        options.MaximumHistoryPages.Should().Be(1_000);
        options.MaximumHistoryItems.Should().Be(100_000);
        options.HttpTimeout.Should().BeGreaterThan(TimeSpan.Zero);
        options.HttpTimeout.Should().NotBe(Timeout.InfiniteTimeSpan);
    }

    [Theory]
    [InlineData("Scrob:BaseUrl", "http://8.8.8.8:7330")]
    [InlineData("Scrob:BaseUrl", "http://192.168.1.20:7330")]
    [InlineData("Scrob:ListId", "0")]
    [InlineData("Scrob:ApiKey", "  ")]
    [InlineData("Scrob:SourcePollInterval", "00:04:59")]
    [InlineData("Scrob:FullSyncInterval", "05:59:59")]
    [InlineData("Scrob:HistoryPageSize", "99")]
    [InlineData("Scrob:MaximumHistoryPages", "0")]
    [InlineData("Scrob:MaximumHistoryItems", "0")]
    [InlineData("Scrob:HttpTimeout", "00:00:00")]
    public void AddWatchlistInfrastructure_InvalidScrobConfiguration_IsRejected(
        string key,
        string value)
    {
        Dictionary<string, string?> settings = ValidScrobConfiguration();
        settings[key] = value;
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        Action resolve = () =>
            _ = provider.GetRequiredService<IOptions<ScrobOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void AddWatchlistInfrastructure_ExplicitPrivateLanHttp_IsAccepted()
    {
        Dictionary<string, string?> settings = ValidScrobConfiguration();
        settings["Scrob:BaseUrl"] = "http://192.168.1.20:7330";
        settings["Scrob:AllowPrivateLanHttp"] = "true";
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        ScrobOptions options = provider.GetRequiredService<IOptions<ScrobOptions>>().Value;

        options.BaseUrl.Should().Be("http://192.168.1.20:7330");
        options.AllowPrivateLanHttp.Should().BeTrue();
    }

    [Fact]
    public void AddWatchlistInfrastructure_ExplicitPublicHttp_IsRejected()
    {
        Dictionary<string, string?> settings = ValidScrobConfiguration();
        settings["Scrob:BaseUrl"] = "http://8.8.8.8:7330";
        settings["Scrob:AllowPrivateLanHttp"] = "true";
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        Action resolve = () =>
            _ = provider.GetRequiredService<IOptions<ScrobOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void AddWatchlistInfrastructure_RegistersSingletonClientAndCollector()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(ValidScrobConfiguration())
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        IScrobTvClient firstClient = provider.GetRequiredService<IScrobTvClient>();
        IScrobTvClient secondClient = provider.GetRequiredService<IScrobTvClient>();
        ScrobTvSourceCollector firstCollector =
            provider.GetRequiredService<ScrobTvSourceCollector>();
        ScrobTvSourceCollector secondCollector =
            provider.GetRequiredService<ScrobTvSourceCollector>();

        firstClient.Should().BeOfType<ScrobTvClient>();
        secondClient.Should().BeSameAs(firstClient);
        secondCollector.Should().BeSameAs(firstCollector);
    }

    [Fact]
    public void AddWatchlistInfrastructure_RedactsEveryScrobHeaderValueFromFactoryLogs()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(ValidScrobConfiguration())
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        HttpClientFactoryOptions options = provider
            .GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(ScrobTvClient.HttpClientName);

        options.ShouldRedactHeaderValue("X-Api-Key").Should().BeTrue();
        options.ShouldRedactHeaderValue("Accept").Should().BeTrue();
    }

    [Fact]
    public void AddWatchlistInfrastructure_ScrobPrimaryHandlerDisablesAmbientForwarding()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(ValidScrobConfiguration())
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        HttpMessageHandler handler = provider
            .GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(ScrobTvClient.HttpClientName);
        while (handler is DelegatingHandler delegatingHandler)
        {
            handler = delegatingHandler.InnerHandler!;
        }

        SocketsHttpHandler primaryHandler = handler.Should()
            .BeOfType<SocketsHttpHandler>()
            .Subject;
        primaryHandler.AllowAutoRedirect.Should().BeFalse();
        primaryHandler.UseProxy.Should().BeFalse();
        primaryHandler.UseCookies.Should().BeFalse();
    }

    [Fact]
    public async Task GetWatchlistAsync_Redirect_DoesNotFollowOrForwardApiKey()
    {
        using TcpListener sourceListener = new(IPAddress.Loopback, 0);
        using TcpListener redirectTargetListener = new(IPAddress.Loopback, 0);
        sourceListener.Start();
        redirectTargetListener.Start();
        int sourcePort = ((IPEndPoint)sourceListener.LocalEndpoint).Port;
        int redirectTargetPort = ((IPEndPoint)redirectTargetListener.LocalEndpoint).Port;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        Task<string> sourceRequest = ServeSingleRequestAsync(
            sourceListener,
            HttpStatusCode.Found,
            $"Location: http://127.0.0.1:{redirectTargetPort}/redirect-target\r\n",
            timeout.Token);
        Task<string> redirectTargetRequest = ServeSingleRequestAsync(
            redirectTargetListener,
            HttpStatusCode.OK,
            "Content-Type: application/json\r\n",
            timeout.Token,
            "{}");

        Dictionary<string, string?> settings = ValidScrobConfiguration();
        settings["Scrob:BaseUrl"] = $"http://127.0.0.1:{sourcePort}";
        settings["Scrob:AllowPrivateLanHttp"] = "true";
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        IScrobTvClient client = provider.GetRequiredService<IScrobTvClient>();

        Func<Task> action = async () => await client.GetWatchlistAsync(
            ListId,
            timeout.Token);

        await action.Should().ThrowAsync<ScrobSourceUnavailableException>();
        (await sourceRequest).Should().Contain($"X-Api-Key: {ApiKey}");
        Task completed = await Task.WhenAny(
            redirectTargetRequest,
            Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token));
        completed.Should().NotBeSameAs(redirectTargetRequest);
        timeout.Cancel();
        Func<Task> waitForRedirectTarget = async () => await redirectTargetRequest;
        await waitForRedirectTarget.Should().ThrowAsync<OperationCanceledException>();
    }

    public static TheoryData<string> MalformedListResponses => new()
    {
        PublicListJson(ListId, [123]),
        PrivateListJson(ListId + 1, [123], []),
        PrivateListJson(ListId, [0], []),
        PrivateListJson(ListId, [123, 123], []),
        PrivateListJson(ListId, [123], [], itemCountOverride: 2),
        PrivateListWithMismatchedItemListIdJson(ListId, 99)
    };

    public static TheoryData<string> InvalidOwnershipEvidenceResponses => new()
    {
        PrivateListWithoutOwnerEvidenceJson(ListId),
        PrivateListJson(ListId, [123], [])
            .Replace("\"is_owner\": true", "\"is_owner\": false"),
        PrivateListWithoutItemListIdJson(ListId),
        PrivateListWithMismatchedMediaItemListIdJson(ListId, 99, "movie"),
        PrivateListWithMismatchedMediaItemListIdJson(ListId, 99, "episode"),
        PrivateListWithMismatchedMediaItemListIdJson(ListId, 99, "person")
    };

    private static void AssertRedacted(ScrobSourceMalformedException exception)
    {
        exception.Message.Should().Be("The Scrob response could not be parsed.");
        exception.InnerException.Should().BeNull();
    }

    private static ScrobTvClient CreateClient(
        TrackingScrobHttpClientFactory factory,
        int maximumHistoryPages = 1_000,
        int maximumHistoryItems = 100_000,
        TimeSpan? httpTimeout = null)
    {
        ScrobOptions options = new()
        {
            BaseUrl = "https://scrob.test",
            ApiKey = ApiKey,
            ListId = ListId,
            MaximumHistoryPages = maximumHistoryPages,
            MaximumHistoryItems = maximumHistoryItems,
            HttpTimeout = httpTimeout ?? TimeSpan.FromSeconds(30)
        };
        return new ScrobTvClient(factory, Options.Create(options));
    }

    private static Dictionary<string, string?> ValidScrobConfiguration()
    {
        return new Dictionary<string, string?>
        {
            ["Scrob:BaseUrl"] = "https://scrob.test",
            ["Scrob:ListId"] = ListId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Scrob:ApiKey"] = ApiKey
        };
    }

    private static string PrivateListJson(
        int listId,
        IReadOnlyList<int> seriesIds,
        IReadOnlyList<int> movieIds,
        string seriesTitle = "Private series title",
        int? itemCountOverride = null)
    {
        List<string> items = [];
        int itemId = 1;
        foreach (int seriesId in seriesIds)
        {
            items.Add(ListItemJson(itemId++, listId, seriesId, "series", seriesTitle));
        }

        foreach (int movieId in movieIds)
        {
            items.Add(ListItemJson(itemId++, listId, movieId, "movie", "Private movie title"));
        }

        int itemCount = itemCountOverride ?? items.Count;
        return $$"""
            {
              "id": {{listId}},
              "name": "TV Watchlist",
              "description": null,
              "privacy_level": "private",
              "item_count": {{itemCount}},
              "created_at": "2026-08-01T10:00:00",
              "updated_at": "2026-08-05T20:00:00",
              "preview_posters": [],
              "items": [{{string.Join(",", items)}}],
              "is_owner": true
            }
            """;
    }

    private static string PrivateListWithMediaTypesJson(
        params (int TmdbId, string MediaType)[] mediaItems)
    {
        string items = string.Join(
            ",",
            mediaItems.Select((item, index) => ListItemJson(
                index + 1,
                ListId,
                item.TmdbId,
                item.MediaType,
                "Private media title")));
        return $$"""
            {
              "id": {{ListId}},
              "name": "TV Watchlist",
              "description": null,
              "privacy_level": "private",
              "item_count": {{mediaItems.Length}},
              "created_at": "2026-08-01T10:00:00",
              "updated_at": "2026-08-05T20:00:00",
              "preview_posters": [],
              "items": [{{items}}],
              "is_owner": true
            }
            """;
    }

    private static string PublicListJson(int listId, IReadOnlyList<int> seriesIds)
    {
        return PrivateListJson(listId, seriesIds, [])
            .Replace("\"privacy_level\": \"private\"", "\"privacy_level\": \"public\"");
    }

    private static string PrivateListWithMismatchedItemListIdJson(int listId, int itemListId)
    {
        return $$"""
            {
              "id": {{listId}},
              "name": "TV Watchlist",
              "description": null,
              "privacy_level": "private",
              "item_count": 1,
              "created_at": "2026-08-01T10:00:00",
              "updated_at": "2026-08-05T20:00:00",
              "preview_posters": [],
              "items": [{{ListItemJson(1, itemListId, 123, "series", "Private title")}}],
              "is_owner": true
            }
            """;
    }

    private static string PrivateListWithoutOwnerEvidenceJson(int listId)
    {
        return PrivateListJson(listId, [123], [])
            .Replace(",\r\n  \"is_owner\": true", string.Empty)
            .Replace(",\n  \"is_owner\": true", string.Empty);
    }

    private static string PrivateListWithoutItemListIdJson(int listId)
    {
        return PrivateListJson(listId, [], [456])
            .Replace($"\"list_id\": {listId},", string.Empty);
    }

    private static string PrivateListWithMismatchedMediaItemListIdJson(
        int listId,
        int itemListId,
        string mediaType)
    {
        return PrivateListWithMediaTypesJson((456, mediaType))
            .Replace($"\"list_id\": {listId},", $"\"list_id\": {itemListId},");
    }

    private static string ListItemJson(
        int itemId,
        int listId,
        int tmdbId,
        string mediaType,
        string title)
    {
        return $$"""
            {
              "id": {{itemId}},
              "list_id": {{listId}},
              "added_at": "2026-08-05T19:00:00",
              "sort_order": 0,
              "notes": null,
              "media": {
                "id": {{1000 + itemId}},
                "tmdb_id": {{tmdbId}},
                "type": "{{mediaType}}",
                "title": "{{title}}",
                "poster_path": null,
                "backdrop_path": null,
                "release_date": null,
                "tmdb_rating": null,
                "season_number": null,
                "episode_number": null,
                "adult": false,
                "library": null,
                "in_library": false,
                "tvdb_sourced": false
              }
            }
            """;
    }

    private static string HistoryJson(
        int page,
        int pageSize,
        int totalResults,
        int totalPages,
        IReadOnlyList<string> events)
    {
        return $$"""
            {
              "page": {{page}},
              "page_size": {{pageSize}},
              "total_results": {{totalResults}},
              "total_pages": {{totalPages}},
              "results": [{{string.Join(",", events)}}]
            }
            """;
    }

    private static string HistoryEventJson(
        int eventId,
        int tmdbId,
        int seasonNumber,
        int episodeNumber,
        string? watchedAt)
    {
        string timestamp = watchedAt is null ? "null" : $"\"{watchedAt}\"";
        return $$"""
            {
              "id": {{eventId}},
              "media": {
                "id": {{5000 + eventId}},
                "tmdb_id": {{9000 + eventId}},
                "type": "episode",
                "title": "Private episode title",
                "overview": null,
                "poster_path": null,
                "backdrop_path": null,
                "release_date": "2026-08-01",
                "tmdb_rating": null,
                "user_rating": null,
                "season_number": {{seasonNumber}},
                "episode_number": {{episodeNumber}},
                "runtime": 45,
                "tagline": null,
                "genres": [],
                "tvdb_sourced": false,
                "show_title": "Private show title",
                "show_poster_path": null,
                "show_tmdb_id": {{tmdbId}},
                "show_tvdb_id": 8000
              },
              "user_id": 1,
              "watched_at": {{timestamp}},
              "progress_seconds": 2700,
              "progress_percent": 1.0,
              "completed": true,
              "play_count": 1
            }
            """;
    }

    private static string NextUpJson(params string[] items)
    {
        return $$"""{"next_up":[{{string.Join(",", items)}}]}""";
    }

    private static string NextUpItemJson(
        int tmdbId,
        int tmdbEpisodeId,
        int seasonNumber,
        int episodeNumber,
        string title = "Private next episode title")
    {
        return $$"""
            {
              "id": 500,
              "tmdb_id": {{tmdbEpisodeId}},
              "type": "episode",
              "title": "{{title}}",
              "overview": null,
              "poster_path": null,
              "backdrop_path": null,
              "release_date": "2026-08-05",
              "tmdb_rating": null,
              "season_number": {{seasonNumber}},
              "episode_number": {{episodeNumber}},
              "runtime": 45,
              "genres": [],
              "library": null,
              "in_library": false,
              "show_id": 77,
              "tvdb_sourced": false,
              "show_title": "Private show title",
              "show_poster_path": null,
              "show_backdrop_path": null,
              "show_tmdb_id": {{tmdbId}},
              "show_tvdb_id": 8000,
              "next_up_hidden": false
            }
            """;
    }

    private static HttpResponseMessage JsonResponse(string body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private static async Task<string> ServeSingleRequestAsync(
        TcpListener listener,
        HttpStatusCode statusCode,
        string headers,
        CancellationToken cancellationToken,
        string body = "")
    {
        using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using NetworkStream stream = client.GetStream();
        byte[] requestBuffer = new byte[8 * 1024];
        int requestLength = await stream.ReadAsync(requestBuffer, cancellationToken);
        string request = Encoding.ASCII.GetString(requestBuffer, 0, requestLength);
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string responseHead =
            $"HTTP/1.1 {(int)statusCode} {statusCode}\r\n"
            + headers
            + $"Content-Length: {bodyBytes.Length}\r\n"
            + "Connection: close\r\n\r\n";
        byte[] responseHeadBytes = Encoding.ASCII.GetBytes(responseHead);
        await stream.WriteAsync(responseHeadBytes, cancellationToken);
        await stream.WriteAsync(bodyBytes, cancellationToken);
        return request;
    }

    private sealed class RecordingScrobHandler(
        Func<RecordedScrobRequest, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        public List<RecordedScrobRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.Headers.TryGetValues("X-Api-Key", out IEnumerable<string>? apiKeyValues);
            RecordedScrobRequest recordedRequest = new(
                request.Method,
                request.RequestUri!.PathAndQuery,
                apiKeyValues?.SingleOrDefault(),
                request.Headers.Authorization);
            Requests.Add(recordedRequest);
            return Task.FromResult(responseFactory(recordedRequest));
        }
    }

    private sealed class TrackingScrobHttpClientFactory(HttpMessageHandler handler)
        : IHttpClientFactory
    {
        public List<TrackingScrobHttpClient> CreatedClients { get; } = [];

        public HttpClient CreateClient(string name)
        {
            name.Should().Be("ScrobTv");
            TrackingScrobHttpClient client = new(handler)
            {
                BaseAddress = new Uri("https://scrob.test"),
                Timeout = Timeout.InfiniteTimeSpan
            };
            CreatedClients.Add(client);
            return client;
        }
    }

    private sealed class TrackingScrobHttpClient(HttpMessageHandler handler)
        : HttpClient(handler, disposeHandler: false);

    private sealed record RecordedScrobRequest(
        HttpMethod Method,
        string PathAndQuery,
        string? ApiKey,
        AuthenticationHeaderValue? Authorization);
}
