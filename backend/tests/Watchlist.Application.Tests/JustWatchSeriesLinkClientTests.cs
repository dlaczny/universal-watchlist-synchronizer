using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class JustWatchSeriesLinkClientTests
{
    private const string Shows =
        """
        {"data":{"popularTitles":{"edges":[
          {"node":{"content":{"externalIds":{"tmdbId":"1"}},"seasons":[],"offers":[]}},
          {"node":{"content":{"externalIds":{"tmdbId":"76479"}},
            "seasons":[{"id":"tss1","content":{"seasonNumber":1}},{"id":"tss3","content":{"seasonNumber":3}}],
            "offers":[{"monetizationType":"FLATRATE","package":{"packageId":119,"clearName":"Prime"},
              "standardWebURL":"https://app.primevideo.com/series"}]}}
        ]}}}
        """;

    private const string Season =
        """
        {"data":{"node":{"episodes":[
          {"content":{"episodeNumber":3},"offers":[]},
          {"content":{"episodeNumber":4},"offers":[
            {"monetizationType":"FLATRATE","package":{"packageId":119,"clearName":"Prime"},
             "standardWebURL":"https://app.primevideo.com/s3e4"}]}
        ]}}}
        """;

    [Fact]
    public async Task GetSeriesLinksAsync_OpensTheRequestedEpisodeAndCachesIt()
    {
        QueueHandler handler = new(Shows, Season);
        JustWatchSeriesLinkClient client = CreateClient(handler);

        IReadOnlyList<StreamingLink> links = await Get(client, 3, 4);
        await Get(client, 3, 4);

        links.Should().Equal(new StreamingLink(119, "Prime", "https://app.primevideo.com/s3e4", null, null));
        handler.Bodies.Should().HaveCount(2);
        handler.Bodies[1].Should().Contain("tss3");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(2, 1)]
    [InlineData(3, 9)]
    public async Task GetSeriesLinksAsync_WhenEpisodeIsUnknown_OpensTheSeries(int? season, int? episode)
    {
        IReadOnlyList<StreamingLink> links = await Get(CreateClient(new QueueHandler(Shows, Season)), season, episode);

        links.Should().ContainSingle().Which.WebUrl.Should().Be("https://app.primevideo.com/series");
    }

    [Fact]
    public async Task GetSeriesLinksAsync_WhenJustWatchFails_ReturnsNothingAndPauses()
    {
        QueueHandler handler = new("not json");
        JustWatchSeriesLinkClient client = CreateClient(handler);

        (await Get(client, 3, 4)).Should().BeEmpty();
        (await Get(client, 3, 5)).Should().BeEmpty();

        handler.Bodies.Should().ContainSingle();
    }

    private static Task<IReadOnlyList<StreamingLink>> Get(JustWatchSeriesLinkClient client, int? season, int? episode)
    {
        return client.GetSeriesLinksAsync(
            new StreamingLinkRequest(76479, ["The Boys"], "PL", [119]),
            season,
            episode,
            CancellationToken.None);
    }

    private static JustWatchSeriesLinkClient CreateClient(QueueHandler handler)
    {
        return new JustWatchSeriesLinkClient(
            new SingleClientFactory(handler),
            Options.Create(new JustWatchOptions()),
            TimeProvider.System,
            NullLogger<JustWatchSeriesLinkClient>.Instance);
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class QueueHandler(params string[] responses) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responses[Bodies.Count - 1])
            };
        }
    }
}
