using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class JustWatchStreamingLinkClientTests
{
    private const string TvIntent =
        "intent://play.hbomax.com/video/watch/1#Intent;scheme=https;end";

    private const string MatchingResponse =
        """
        {"data":{"popularTitles":{"edges":[
          {"node":{"content":{"externalIds":{"tmdbId":"999"}},"offers":[
            {"monetizationType":"FLATRATE","package":{"packageId":119,"clearName":"Wrong movie"},
             "standardWebURL":"https://app.primevideo.com/wrong","androidUrl":null,"androidTvUrl":null}]}},
          {"node":{"content":{"externalIds":{"tmdbId":"1081003"}},"offers":[
            {"monetizationType":"RENT","package":{"packageId":119,"clearName":"Amazon Video"},
             "standardWebURL":"https://app.primevideo.com/rent","androidUrl":null,"androidTvUrl":null},
            {"monetizationType":"FLATRATE","package":{"packageId":8,"clearName":"Netflix"},
             "standardWebURL":"https://www.netflix.com/title/1","androidUrl":null,"androidTvUrl":null},
            {"monetizationType":"FLATRATE","package":{"packageId":1773,"clearName":"SkyShowtime"},
             "standardWebURL":"https://www.skyshowtime.com/pl/1",
             "androidUrl":"javascript:alert(1)","androidTvUrl":"file:///sdcard/1"},
            {"monetizationType":"FLATRATE","package":{"packageId":1899,"clearName":"HBO Max"},
             "standardWebURL":"https://play.hbomax.com/show/1",
             "androidUrl":"https://play.hbomax.com/video/watch/1",
             "androidTvUrl":"intent://play.hbomax.com/video/watch/1#Intent;scheme=https;end"},
            {"monetizationType":"FLATRATE","package":{"packageId":1899,"clearName":"HBO Max"},
             "standardWebURL":"https://play.hbomax.com/show/duplicate",
             "androidUrl":null,"androidTvUrl":null}]}}
        ]}}}
        """;

    private const string EmptyResponse = """{"data":{"popularTitles":{"edges":[]}}}""";

    [Fact]
    public async Task GetMovieLinksAsync_ReturnsOwnedSubscriptionLinksOfExactMovieInConfiguredOrder()
    {
        QueueHandler handler = new(MatchingResponse);
        JustWatchStreamingLinkClient client = CreateClient(handler);

        IReadOnlyList<StreamingLink>? links = await client.GetMovieLinksAsync(
            CreateRequest("Supergirl"),
            CancellationToken.None);

        links.Should().Equal(
            new StreamingLink(
                1899,
                "HBO Max",
                "https://play.hbomax.com/show/1",
                "https://play.hbomax.com/video/watch/1",
                TvIntent),
            new StreamingLink(1773, "SkyShowtime", "https://www.skyshowtime.com/pl/1", null, null));
    }

    [Fact]
    public async Task GetMovieLinksAsync_WhenFirstTitleHasNoExactMatch_TriesNextTitle()
    {
        QueueHandler handler = new(EmptyResponse, MatchingResponse);
        JustWatchStreamingLinkClient client = CreateClient(handler);

        IReadOnlyList<StreamingLink>? links = await client.GetMovieLinksAsync(
            CreateRequest("Unknown title", "Supergirl"),
            CancellationToken.None);

        links.Should().HaveCount(2);
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task GetMovieLinksAsync_CachesNoMatchAndSuccess()
    {
        QueueHandler handler = new(EmptyResponse);
        JustWatchStreamingLinkClient client = CreateClient(handler);

        IReadOnlyList<StreamingLink>? first = await client.GetMovieLinksAsync(
            CreateRequest("Supergirl"),
            CancellationToken.None);
        IReadOnlyList<StreamingLink>? second = await client.GetMovieLinksAsync(
            CreateRequest("Supergirl"),
            CancellationToken.None);

        first.Should().BeEmpty();
        second.Should().BeEmpty();
        handler.Requests.Should().Be(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"errors":[{"message":"changed schema"}]}""")]
    [InlineData("not json")]
    public async Task GetMovieLinksAsync_WhenJustWatchFails_ReturnsUnknownAndBacksOff(string? body)
    {
        QueueHandler handler = new(body);
        JustWatchStreamingLinkClient client = CreateClient(handler);

        IReadOnlyList<StreamingLink>? first = await client.GetMovieLinksAsync(
            CreateRequest("Supergirl"),
            CancellationToken.None);
        IReadOnlyList<StreamingLink>? second = await client.GetMovieLinksAsync(
            CreateRequest("Supergirl"),
            CancellationToken.None);

        first.Should().BeNull();
        second.Should().BeNull();
        handler.Requests.Should().Be(1);
    }

    [Fact]
    public async Task GetMovieLinksAsync_WhenDisabled_MakesNoRequest()
    {
        QueueHandler handler = new(MatchingResponse);
        JustWatchStreamingLinkClient client = CreateClient(
            handler,
            new JustWatchOptions { Enabled = false });

        IReadOnlyList<StreamingLink>? links = await client.GetMovieLinksAsync(
            CreateRequest("Supergirl"),
            CancellationToken.None);

        links.Should().BeNull();
        handler.Requests.Should().Be(0);
    }

    private static StreamingLinkRequest CreateRequest(params string[] titles)
    {
        return new StreamingLinkRequest(1081003, titles, "PL", [119, 1899, 1773, 283]);
    }

    private static JustWatchStreamingLinkClient CreateClient(
        QueueHandler handler,
        JustWatchOptions? options = null)
    {
        return new JustWatchStreamingLinkClient(
            new SingleClientFactory(handler),
            Options.Create(options ?? new JustWatchOptions()),
            TimeProvider.System,
            NullLogger<JustWatchStreamingLinkClient>.Instance);
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class QueueHandler(params string?[] bodies) : HttpMessageHandler
    {
        private readonly Queue<string?> bodies = new(bodies);

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            string? body = bodies.Dequeue();
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
