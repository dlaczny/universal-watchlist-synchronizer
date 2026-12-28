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
