using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class RadarrDownloadClientTests
{
    [Fact]
    public async Task RequestAsync_WhenMovieIsNew_AddsItWithImportListSettings()
    {
        QueueHandler handler = new(
            "[]",
            """[{"qualityProfileId":4,"rootFolderPath":"/movies","minimumAvailability":"released"}]""",
            "{}");

        MovieDownloadResult result = await CreateClient(handler).RequestAsync(603, CancellationToken.None);

        result.Should().Be(MovieDownloadResult.Added);
        handler.Requests.Should().HaveCount(3);
        handler.Requests[2].Should().StartWith("POST /api/v3/movie {")
            .And.Contain("\"tmdbId\":603")
            .And.Contain("\"qualityProfileId\":4")
            .And.Contain("\"rootFolderPath\":\"/movies\"")
            .And.Contain("\"searchForMovie\":true");
    }

    [Fact]
    public async Task RequestAsync_WhenMovieIsUnmonitored_MonitorsAndSearches()
    {
        QueueHandler handler = new("""[{"id":7,"hasFile":false,"monitored":false}]""", "{}", "{}");

        MovieDownloadResult result = await CreateClient(handler).RequestAsync(603, CancellationToken.None);

        result.Should().Be(MovieDownloadResult.SearchStarted);
        handler.Requests[1].Should().StartWith("PUT /api/v3/movie/7").And.Contain("\"monitored\":true");
        handler.Requests[2].Should().Contain("MoviesSearch").And.Contain("[7]");
    }

    [Fact]
    public async Task RequestAsync_WhenFileExists_ChangesNothing()
    {
        QueueHandler handler = new("""[{"id":7,"hasFile":true,"monitored":false}]""");

        (await CreateClient(handler).RequestAsync(603, CancellationToken.None))
            .Should().Be(MovieDownloadResult.AlreadyDownloaded);
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task RequestAsync_WhenRadarrFailsOrHasNoKey_ReportsIt()
    {
        QueueHandler handler = new([null]);

        (await CreateClient(handler).RequestAsync(603, CancellationToken.None))
            .Should().Be(MovieDownloadResult.Unavailable);
        (await CreateClient(handler, string.Empty).RequestAsync(603, CancellationToken.None))
            .Should().Be(MovieDownloadResult.NotConfigured);
    }

    [Theory]
    [InlineData("[]", "[]", "[]", "none", null, null, false)]
    [InlineData("""[{"id":7,"hasFile":true}]""", "[]", "[]", "downloaded", null, null, false)]
    [InlineData("""[{"id":7,"monitored":false}]""", "[]", "[]", "none", null, null, false)]
    [InlineData("""[{"id":7,"monitored":true}]""", "[]", "[]", "waiting", null, null, false)]
    [InlineData(
        """[{"id":7,"monitored":true}]""",
        "[]",
        """[{"name":"RssSync","status":"started","body":{}},{"name":"MoviesSearch","status":"started","body":{"movieIds":[7]}}]""",
        "searching", null, null, false)]
    [InlineData(
        """[{"id":7,"monitored":true}]""",
        """[{"size":2130137764,"sizeleft":1065068882,"timeleft":"00:35:09","status":"downloading","trackedDownloadStatus":"ok"}]""",
        "[]", "downloading", 50, 36, false)]
    [InlineData(
        """[{"id":7,"monitored":true}]""",
        """[{"size":100,"sizeleft":90,"status":"warning","trackedDownloadStatus":"warning"}]""",
        "[]", "downloading", 10, null, true)]
    [InlineData(
        """[{"id":7,"monitored":true}]""",
        """[{"size":100,"sizeleft":0,"status":"completed","trackedDownloadStatus":"ok"}]""",
        "[]", "importing", null, null, false)]
    public async Task GetStatusAsync_ReportsHowFarTheMovieIs(
        string movies, string queue, string commands, string status, int? progress, int? minutes, bool stalled)
    {
        DownloadStatus result = await CreateClient(new QueueHandler(movies, queue, commands))
            .GetStatusAsync(603, CancellationToken.None);

        result.Should().Be(new DownloadStatus(status, progress, minutes, stalled));
    }

    [Fact]
    public async Task GetStatusAsync_WhenRadarrFailsOrHasNoKey_ReportsIt()
    {
        (await CreateClient(new QueueHandler([null])).GetStatusAsync(603, CancellationToken.None))
            .Status.Should().Be("unavailable");
        (await CreateClient(new QueueHandler(), string.Empty).GetStatusAsync(603, CancellationToken.None))
            .Status.Should().Be("not_configured");
    }

    [Fact]
    public async Task RefreshListsAsync_StartsListSyncAndIgnoresFailures()
    {
        QueueHandler handler = new("{}", null);
        RadarrDownloadClient client = CreateClient(handler);

        await client.RefreshListsAsync(CancellationToken.None);
        await client.RefreshListsAsync(CancellationToken.None);
        await CreateClient(handler, string.Empty).RefreshListsAsync(CancellationToken.None);

        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].Should().StartWith("POST /api/v3/command").And.Contain("ImportListSync");
    }

    private static RadarrDownloadClient CreateClient(HttpMessageHandler handler, string apiKey = "test-key")
    {
        return new RadarrDownloadClient(
            new HttpClient(handler),
            Options.Create(new RadarrOptions { BaseUrl = "http://radarr.example.test", ApiKey = apiKey }),
            NullLogger<RadarrDownloadClient>.Instance);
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
