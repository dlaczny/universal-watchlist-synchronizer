using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TraktTvSourceTests
{
    private const string Activities = """
        {"episodes":{"watched_at":"2026-12-27T20:00:00.000Z"},"shows":{"watchlisted_at":"2026-12-26T10:00:00.000Z"}}
        """;

    private const string Watchlist = """
        [{"listed_at":"2026-12-26T10:00:00.000Z","show":{"title":"B","ids":{"trakt":2,"tmdb":20}}},
         {"listed_at":"2026-12-25T10:00:00.000Z","show":{"title":"No TMDB","ids":{"trakt":3,"tmdb":null}}}]
        """;

    private const string Watched = """
        [{"show":{"title":"A","ids":{"trakt":1,"tmdb":10}},"seasons":[
            {"number":0,"episodes":[{"number":1,"last_watched_at":"2026-12-28T01:00:00.000Z"}]},
            {"number":1,"episodes":[{"number":2,"last_watched_at":"2026-12-27T20:00:00.000Z"},
                                    {"number":1,"last_watched_at":"2026-12-20T20:00:00.000Z"}]}]}]
        """;

    private const string UpNext = """
        [{"show":{"title":"A","ids":{"trakt":1,"tmdb":10}},
          "progress":{"next_episode":{"season":1,"number":3,"ids":{"trakt":13,"tmdb":103}}}},
         {"show":{"title":"C","ids":{"trakt":4,"tmdb":40}},
          "progress":{"next_episode":{"season":1,"number":1,"ids":{"trakt":41,"tmdb":401}}}}]
        """;

    [Fact]
    public async Task CollectAsync_MapsListHistoryAndNextEpisodesByTmdbId()
    {
        TraktHandler handler = new();

        ScrobTvSourceSnapshot snapshot = await CreateSource(handler).CollectAsync(0, CancellationToken.None);

        snapshot.Watchlist.Should().Equal(new ScrobWatchlistShow(20));
        snapshot.CompletedEpisodes.Select(episode => (episode.TmdbId, episode.SeasonNumber, episode.EpisodeNumber))
            .Should().Equal((10, 1, 1), (10, 1, 2));
        snapshot.NextUp.Should().Equal(new ScrobNextUpShow(10, 103, 1, 3));
        snapshot.Fingerprint.HistoryTotalCount.Should().Be(2);
        snapshot.Fingerprint.NewestCompletedEvent!.EpisodeNumber.Should().Be(2);
        handler.Paths.Should().Contain(path => path.StartsWith("/sync/watched/shows?extended=progress&page=2"));
    }

    [Fact]
    public async Task GetFingerprintAsync_WhenNothingChanged_AsksOnlyForActivities()
    {
        TraktHandler handler = new();
        TraktTvSource source = CreateSource(handler);
        ScrobTvSourceSnapshot snapshot = await source.CollectAsync(0, CancellationToken.None);
        handler.Paths.Clear();

        (await source.GetFingerprintAsync(0, CancellationToken.None)).Should().Be(snapshot.Fingerprint);
        handler.Paths.Should().Equal("/sync/last_activities");

        handler.Activities = Activities.Replace("20:00", "21:00", StringComparison.Ordinal);
        await source.GetFingerprintAsync(0, CancellationToken.None);
        handler.Paths.Should().Contain(path => path.StartsWith("/sync/watched/shows"));
    }

    [Fact]
    public async Task CollectAsync_WhenAccountChangesDuringRead_RejectsTheSnapshot()
    {
        TraktHandler handler = new() { ChangeActivitiesEachTime = true };

        await CreateSource(handler).Invoking(source => source.CollectAsync(0, CancellationToken.None))
            .Should().ThrowAsync<ScrobSourceRaceException>();
    }

    [Fact]
    public async Task CollectAsync_WhenAccountIsNotConnected_ReportsUnavailableSource()
    {
        await CreateSource(new TraktHandler(), connected: false)
            .Invoking(source => source.CollectAsync(0, CancellationToken.None))
            .Should().ThrowAsync<ScrobSourceUnavailableException>();
    }

    private static TraktTvSource CreateSource(TraktHandler handler, bool connected = true)
    {
        TraktTvClient client = new(
            new SingleClientFactory(handler),
            Options.Create(new TraktOptions { ClientId = "client-id" }));
        return new TraktTvSource(new Tokens(connected), client, client, NullLogger<TraktTvSource>.Instance);
    }

    private sealed class Tokens(bool connected) : ITraktAccessTokenProvider
    {
        public Task<string> GetValidAccessTokenAsync(CancellationToken cancellationToken)
        {
            return connected
                ? Task.FromResult("token")
                : Task.FromException<string>(new TraktNotConnectedException());
        }

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken)
        {
            return GetValidAccessTokenAsync(cancellationToken);
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://api.example.test") };
        }
    }

    private sealed class TraktHandler : HttpMessageHandler
    {
        private int activityReads;

        public string Activities { get; set; } = TraktTvSourceTests.Activities;

        public bool ChangeActivitiesEachTime { get; init; }

        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.PathAndQuery;
            Paths.Add(path);
            bool firstPage = path.Contains("page=1&", StringComparison.Ordinal);
            string body = path switch
            {
                "/sync/last_activities" => ChangeActivitiesEachTime
                    ? Activities.Replace("20:00", $"2{activityReads++}:00", StringComparison.Ordinal)
                    : Activities,
                _ when path.StartsWith("/sync/watchlist/", StringComparison.Ordinal) => Watchlist,
                _ when !firstPage => "[]",
                _ when path.StartsWith("/sync/watched/", StringComparison.Ordinal) => Watched,
                _ => UpNext
            };
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StringContent(body) };
            response.Headers.Add("X-Pagination-Page-Count", "1");
            return Task.FromResult(response);
        }
    }
}
