using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class ReadyToWatchServiceTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly Fakes fakes = new();

    [Fact]
    public async Task RunAsync_FirstTime_OnlyRemembersWhatIsThere()
    {
        fakes.Completed = [new CompletedDownload(1, "Old")];

        (await RunAsync(Day)).Should().Be(0);

        fakes.Messages.Should().BeEmpty();
        fakes.State!.Known.Should().Equal("movie:1");
    }

    [Fact]
    public async Task RunAsync_AnnouncesEachTitleOnce()
    {
        fakes.State = new ReadyToWatchState(["movie:1"], []);
        fakes.Completed = [new CompletedDownload(1, "Old"), new CompletedDownload(1, "Show", 2), new CompletedDownload(3, "New")];

        (await RunAsync(Day)).Should().Be(2);
        (await RunAsync(Day)).Should().Be(0);
        fakes.Completed = [];
        await RunAsync(Day);
        fakes.Completed = [new CompletedDownload(3, "New")];
        await RunAsync(Day);

        fakes.Messages.Should().Equal("Show, sezon 2\nNew");
    }

    [Fact]
    public async Task RunAsync_AtNightOrAfterAFailure_KeepsTheMessageForLater()
    {
        fakes.State = new ReadyToWatchState([], []);
        fakes.Completed = [new CompletedDownload(3, "New")];

        (await RunAsync(Day.AddHours(-9))).Should().Be(0);
        fakes.Fails = true;
        (await RunAsync(Day)).Should().Be(0);
        fakes.Fails = false;
        (await RunAsync(Day)).Should().Be(1);

        fakes.Messages.Should().Equal("New");
    }

    [Fact]
    public async Task RunAsync_WhenDownloadsCannotBeRead_ChangesNothing()
    {
        fakes.Completed = null;

        await RunAsync(Day);

        fakes.State.Should().BeNull();
    }

    [Fact]
    public async Task GetAsync_ReturnsMoviesWithAFileAndWholeSeasons()
    {
        const string movies = """[{"tmdbId":1,"title":"A","hasFile":true},{"tmdbId":2,"title":"B","hasFile":false}]""";
        const string series = """
            [{"tmdbId":5,"title":"S","seasons":[
              {"seasonNumber":0,"statistics":{"episodeFileCount":1,"totalEpisodeCount":1}},
              {"seasonNumber":1,"statistics":{"episodeFileCount":8,"totalEpisodeCount":8}},
              {"seasonNumber":2,"statistics":{"episodeFileCount":7,"totalEpisodeCount":8}},
              {"seasonNumber":3,"statistics":{"episodeFileCount":2,"totalEpisodeCount":2,"nextAiring":"2027-01-01T00:00:00Z"}},
              {"seasonNumber":4}]}]
            """;
        PathHandler handler = new(path => path.EndsWith("/movie") ? movies : series);

        (await CreateClient(handler).GetAsync(CancellationToken.None)).Should().Equal(
            new CompletedDownload(1, "A"),
            new CompletedDownload(5, "S", 1));
        (await CreateClient(new PathHandler(path => path.EndsWith("/movie") ? movies : null))
            .GetAsync(CancellationToken.None)).Should().BeNull();
    }

    private static CompletedDownloadsClient CreateClient(HttpMessageHandler handler)
    {
        return new CompletedDownloadsClient(
            new HttpClient(handler),
            Options.Create(new RadarrOptions { BaseUrl = "http://radarr", ApiKey = "a" }),
            Options.Create(new SonarrOptions { BaseUrl = "http://sonarr", ApiKey = "b" }),
            NullLogger<CompletedDownloadsClient>.Instance);
    }

    private Task<int> RunAsync(DateTimeOffset now)
    {
        return new ReadyToWatchService(fakes, fakes, fakes, fakes, new UtcClock(now)).RunAsync(CancellationToken.None);
    }

    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class PathHandler(Func<string, string?> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = respond(request.RequestUri!.AbsolutePath);
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class Fakes
        : IReadyToWatchRepository, ICompletedDownloadsClient, ITvShowReadRepository, IPhoneNotifier
    {
        public ReadyToWatchState? State { get; set; }

        public IReadOnlyList<CompletedDownload>? Completed { get; set; }

        public bool Fails { get; set; }

        public List<string> Messages { get; } = [];

        Task<ReadyToWatchState?> IReadyToWatchRepository.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(State);

        public Task SaveAsync(ReadyToWatchState state, CancellationToken cancellationToken)
        {
            State = state;
            return Task.CompletedTask;
        }

        Task<IReadOnlyList<CompletedDownload>?> ICompletedDownloadsClient.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(Completed);

        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
            => Task.FromResult<PublishedTvGeneration?>(null);

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<bool> SendAsync(
            string title,
            string message,
            CancellationToken cancellationToken,
            string? link = null)
        {
            if (!Fails)
            {
                Messages.Add(message);
            }

            return Task.FromResult(!Fails);
        }
    }
}
