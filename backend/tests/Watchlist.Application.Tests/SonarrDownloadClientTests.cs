using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class SonarrDownloadClientTests
{
    private const string NewSeries = """
        [{"title":"New","year":2008,"tvdbId":81189,"tmdbId":1396,"runtime":30,"monitored":true,"monitorNewItems":"all",
          "seasons":[{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":true},
                     {"seasonNumber":2,"monitored":true}]}]
        """;

    private const string Library = """
        [{"qualityProfileId":7,"rootFolderPath":"/tv"},
         {"qualityProfileId":9,"rootFolderPath":"/tv","runtime":50,
          "statistics":{"episodeFileCount":2,"sizeOnDisk":1000}},
         {"qualityProfileId":9,"rootFolderPath":"/tv"}]
        """;

    private const string Found = """[{"id":5,"tvdbId":2,"tmdbId":1396}]""";

    [Fact]
    public async Task PreviewAsync_WhenSeriesIsNew_OnlyReads()
    {
        QueueHandler handler = new(NewSeries, Library, """{"name":"Any"}""");

        SeriesDownloadPreviewResult result = await CreateClient(handler).PreviewAsync(1396, CancellationToken.None);

        result.Error.Should().BeNull();
        result.Preview!.InSonarr.Should().BeFalse();
        result.Preview.QualityProfile.Should().Be("Any");
        result.Preview.EstimatedEpisodeBytes.Should().Be(300);
        result.Preview.RootFolder.Should().Be("/tv");
        result.Preview.Seasons.Select(season => season.SeasonNumber).Should().Equal(1, 2);
        result.Preview.Seasons.Should().OnlyContain(season => !season.Monitored && !season.Complete);
        handler.Requests.Should().OnlyContain(request => request.StartsWith("GET "));
        handler.Requests[2].Should().Contain("qualityprofile/9");
    }

    [Fact]
    public async Task RequestSeasonAsync_WhenSeriesIsNew_MonitorsOnlyThatSeason()
    {
        QueueHandler handler = new(NewSeries, Library, "{}");

        (await CreateClient(handler).RequestSeasonAsync(1396, 2, CancellationToken.None))
            .Should().Be(SeriesDownloadResult.Added);

        handler.Requests[2].Should().StartWith("POST /api/v3/series {");
        JsonNode body = JsonNode.Parse(handler.Requests[2]["POST /api/v3/series ".Length..])!;
        MonitoredSeasons(body).Should().Equal(2);
        body["qualityProfileId"]!.GetValue<int>().Should().Be(9);
        body["monitorNewItems"]!.GetValue<string>().Should().Be("none");
        body["addOptions"]!["searchForMissingEpisodes"]!.GetValue<bool>().Should().BeTrue();
        body["addOptions"]!["monitor"].Should().BeNull();
    }

    [Theory]
    [InlineData(true, new[] { 1, 2 })]
    [InlineData(false, new[] { 2 })]
    public async Task RequestSeasonAsync_WhenSeriesExists_MonitorsAndSearchesTheSeason(
        bool seriesMonitored,
        int[] expectedSeasons)
    {
        QueueHandler handler = new(Found, Existing(seriesMonitored, 0), "{}", "{}");

        (await CreateClient(handler).RequestSeasonAsync(1396, 2, CancellationToken.None))
            .Should().Be(SeriesDownloadResult.SearchStarted);

        handler.Requests[2].Should().StartWith("PUT /api/v3/series/5 ");
        JsonNode body = JsonNode.Parse(handler.Requests[2]["PUT /api/v3/series/5 ".Length..])!;
        body["monitored"]!.GetValue<bool>().Should().BeTrue();
        MonitoredSeasons(body).Should().Equal(expectedSeasons);
        handler.Requests[3].Should().Contain("SeasonSearch").And.Contain("\"seasonNumber\":2");
    }

    [Fact]
    public async Task RequestSeasonAsync_WhenSeasonIsComplete_ChangesNothing()
    {
        QueueHandler handler = new(Found, Existing(true, 6));

        (await CreateClient(handler).RequestSeasonAsync(1396, 2, CancellationToken.None))
            .Should().Be(SeriesDownloadResult.AlreadyDownloaded);
        handler.Requests.Should().OnlyContain(request => request.StartsWith("GET "));
    }

    [Fact]
    public async Task RequestSeasonAsync_WhenSeasonOrSeriesIsUnknown_ChangesNothing()
    {
        QueueHandler handler = new(NewSeries, """[{"title":"Other","tvdbId":1,"tmdbId":77}]""");
        SonarrDownloadClient client = CreateClient(handler);

        (await client.RequestSeasonAsync(1396, 3, CancellationToken.None)).Should().Be(SeriesDownloadResult.NotFound);
        (await client.RequestSeasonAsync(1396, 1, CancellationToken.None)).Should().Be(SeriesDownloadResult.NotFound);
        handler.Requests.Should().OnlyContain(request => request.StartsWith("GET "));
    }

    [Theory]
    [InlineData("""[{"seasonNumber":2,"downloadId":"a","size":100,"sizeleft":60,"timeleft":"00:09:30"},{"seasonNumber":2,"downloadId":"a","size":100,"sizeleft":60},{"seasonNumber":2,"downloadId":"b","size":100,"sizeleft":100,"timeleft":"01:00:00"},{"seasonNumber":1,"downloadId":"c","size":100,"sizeleft":0}]""", "[]", "downloading", 20, 60)]
    [InlineData("[]", """[{"name":"SeasonSearch","status":"started","body":{"seriesId":5,"seasonNumber":2}}]""", "searching", null, null)]
    [InlineData("[]", """[{"name":"SeasonSearch","status":"started","body":{"seriesId":5,"seasonNumber":1}}]""", "waiting", null, null)]
    public async Task GetSeasonStatusAsync_FollowsTheSeason(
        string queue,
        string commands,
        string status,
        int? progress,
        int? minutes)
    {
        QueueHandler handler = new(
            """[{"id":5,"tmdbId":1396,"monitored":true,"seasons":[{"seasonNumber":2,"monitored":true}]}]""",
            queue,
            commands);

        (await CreateClient(handler).GetSeasonStatusAsync(1396, 2, CancellationToken.None))
            .Should().Be(new DownloadStatus(status, progress, minutes));

        handler.Requests.Should().OnlyContain(request => request.StartsWith("GET "));
    }

    [Fact]
    public async Task GetFreeBytesAsync_SubtractsUnfinishedDownloads()
    {
        QueueHandler handler = new(
            """[{"qualityProfileId":7,"rootFolderPath":"/tv"}]""",
            """[{"path":"/old","freeSpace":1},{"path":"/tv/","freeSpace":500}]""",
            """[{"downloadId":"a","sizeleft":100},{"downloadId":"a","sizeleft":100},{"downloadId":"b","sizeleft":50}]""");

        (await CreateClient(handler).GetFreeBytesAsync(CancellationToken.None)).Should().Be(350);
        (await CreateClient(new QueueHandler("[]")).GetFreeBytesAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task GetSeasonStatusAsync_WhenNotRequestedOrDownloaded_SaysSo()
    {
        string Library(int files) => "[" + Existing(true, files) + "]";

        (await CreateClient(new QueueHandler(Library(0), "[]")).GetSeasonStatusAsync(1396, 2, CancellationToken.None))
            .Status.Should().Be("none");
        (await CreateClient(new QueueHandler(Library(6), "[]")).GetSeasonStatusAsync(1396, 2, CancellationToken.None))
            .Status.Should().Be("downloaded");
        (await CreateClient(new QueueHandler("[]")).GetSeasonStatusAsync(1396, 2, CancellationToken.None))
            .Status.Should().Be("none");
    }

    [Fact]
    public async Task Requests_WhenSonarrFailsOrHasNoKey_ReportIt()
    {
        QueueHandler handler = new([null]);

        (await CreateClient(handler).RequestSeasonAsync(1396, 1, CancellationToken.None))
            .Should().Be(SeriesDownloadResult.Unavailable);
        (await CreateClient(handler, string.Empty).PreviewAsync(1396, CancellationToken.None))
            .Should().Be(new SeriesDownloadPreviewResult(null, SeriesDownloadResult.NotConfigured));
    }

    private static string Existing(bool monitored, int files)
    {
        return new JsonObject
        {
            ["id"] = 5,
            ["title"] = "Existing",
            ["tvdbId"] = 2,
            ["tmdbId"] = 1396,
            ["monitored"] = monitored,
            ["seasons"] = new JsonArray(
                new JsonObject { ["seasonNumber"] = 1, ["monitored"] = true },
                new JsonObject
                {
                    ["seasonNumber"] = 2,
                    ["monitored"] = false,
                    ["statistics"] = new JsonObject { ["episodeFileCount"] = files, ["totalEpisodeCount"] = 6 }
                })
        }.ToJsonString();
    }

    private static IEnumerable<int> MonitoredSeasons(JsonNode series)
    {
        return series["seasons"]!.AsArray()
            .Where(season => season!["monitored"]!.GetValue<bool>())
            .Select(season => season!["seasonNumber"]!.GetValue<int>());
    }

    private static SonarrDownloadClient CreateClient(HttpMessageHandler handler, string apiKey = "test-key")
    {
        return new SonarrDownloadClient(
            new HttpClient(handler),
            Options.Create(new SonarrOptions { BaseUrl = "http://sonarr.example.test", ApiKey = apiKey }),
            NullLogger<SonarrDownloadClient>.Instance);
    }

    private sealed class QueueHandler(params string?[] bodies) : HttpMessageHandler
    {
        private readonly Queue<string?> bodies = new(bodies);

        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string content = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {content}");
            string? body = bodies.Dequeue();
            return body is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}
