using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class WatchedCleanupClientTests
{
    private static readonly StoredTitle Movie = new(7, 70, null, "Movie", 5);
    private static readonly StoredTitle Season = new(9, 90, 2, "Show, sezon 2", 8, true, 8);

    [Fact]
    public async Task GetAsync_ReadsSizesAndTheDiskOfTheLibrary()
    {
        Handler handler = new(new()
        {
            ["GET movie"] = """
                [{"id":7,"tmdbId":70,"title":"Movie","hasFile":true,"sizeOnDisk":5,"path":"/media/Movies/Movie"},
                 {"id":8,"tmdbId":80,"title":"Missing","hasFile":false,"sizeOnDisk":0,"path":"/media/Movies/Missing"}]
                """,
            ["GET diskspace"] = """
                [{"path":"/","freeSpace":1,"totalSpace":2},{"path":"/media","freeSpace":30,"totalSpace":100}]
                """,
            ["GET series"] = """
                [{"id":9,"tmdbId":90,"title":"Show","seasons":[
                  {"seasonNumber":0,"statistics":{"sizeOnDisk":3,"episodeFileCount":1,"totalEpisodeCount":1}},
                  {"seasonNumber":1,"statistics":{"sizeOnDisk":0,"episodeFileCount":0,"totalEpisodeCount":8}},
                  {"seasonNumber":2,"statistics":{"sizeOnDisk":8,"episodeFileCount":8,"totalEpisodeCount":8}},
                  {"seasonNumber":3,"statistics":{"sizeOnDisk":4,"episodeFileCount":3,"totalEpisodeCount":8}}]}]
                """
        });

        StoredTitles stored = (await Client(handler).GetAsync(CancellationToken.None))!;

        (stored.TotalBytes, stored.FreeBytes).Should().Be((100, 30));
        stored.Titles.Should().Equal(
            Movie,
            Season,
            Season with { SeasonNumber = 3, Title = "Show, sezon 3", Bytes = 4, Complete = false });
    }

    [Fact]
    public async Task GetAsync_WhenAManagerFails_ReturnsNull()
    {
        (await Client(new Handler([])).GetAsync(CancellationToken.None)).Should().BeNull();
    }

    [Theory]
    [InlineData("A", "B", 10, "Existing file meets cutoff", true)]
    [InlineData("A", "a", 10, "Existing file meets cutoff", false)]
    [InlineData("A", "B", 9, "Existing file meets cutoff", false)]
    [InlineData("A", "B", 10, "Release is blocklisted", false)]
    public async Task CanDownloadAgain_NeedsTwoWantedReleasesWithSeeders(
        string first, string second, int seeders, string rejection, bool expected)
    {
        string Release(string title, int seeds, string reason) =>
            $$"""{"title":"{{title}}","mappedMovieId":7,"protocol":"torrent","seeders":{{seeds}},"rejections":["{{reason}}"]}""";
        Handler handler = new(new()
        {
            ["GET release?movieId=7"] =
                $"[{Release(first, 50, "Existing file on disk")},{Release(second, seeders, rejection)}]"
        });

        (await Client(handler).CanDownloadAgainAsync(Movie, CancellationToken.None)).Should().Be(expected);
        (await Client(new Handler([])).CanDownloadAgainAsync(Movie, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task CanDownloadAgain_ForASeason_CountsOnlyWholeSeasons()
    {
        string Release(string title, bool full, int season) => $$"""
            {"title":"{{title}}","mappedSeriesId":9,"mappedSeasonNumber":{{season}},"fullSeason":{{(full ? "true" : "false")}},
             "protocol":"torrent","seeders":50,"rejections":[]}
            """;
        Handler Handler(params string[] releases) => new(new()
        {
            ["GET release?seriesId=9&seasonNumber=2"] = $"[{string.Join(',', releases)}]"
        });

        (await Client(Handler(Release("A", true, 2), Release("B", false, 2), Release("C", true, 1)))
            .CanDownloadAgainAsync(Season, CancellationToken.None)).Should().BeFalse();
        (await Client(Handler(Release("A", true, 2), Release("B", true, 2)))
            .CanDownloadAgainAsync(Season, CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteFiles_ForAMovie_StopsMonitoringFirst()
    {
        Handler handler = new(new()
        {
            ["GET queue/details?movieId=7"] = "[]",
            ["GET movie/7"] = """{"id":7,"monitored":true,"movieFile":{"id":33}}""",
            ["PUT movie/7"] = "{}",
            ["DELETE moviefile/33"] = "{}"
        });
        handler.After("PUT movie/7", "GET movie/7", """{"id":7,"monitored":false,"movieFile":{"id":33}}""");

        (await Client(handler).DeleteFilesAsync(Movie, CancellationToken.None)).Should().BeTrue();

        handler.Changes.Should().HaveCount(2);
        handler.Changes[0].Should().StartWith("PUT movie/7").And.Contain("\"monitored\":false");
        handler.Changes[1].Should().Be("DELETE moviefile/33");
    }

    [Theory]
    [InlineData("""[{"movieId":7}]""")]
    [InlineData("[]")]
    public async Task DeleteFiles_WhenItWouldComeBack_DeletesNothing(string queue)
    {
        // Either a download is running, or Radarr did not save the change.
        Handler handler = new(new()
        {
            ["GET queue/details?movieId=7"] = queue,
            ["GET movie/7"] = """{"id":7,"monitored":true,"movieFile":{"id":33}}""",
            ["PUT movie/7"] = "{}",
            ["DELETE moviefile/33"] = "{}"
        });

        (await Client(handler).DeleteFilesAsync(Movie, CancellationToken.None)).Should().BeFalse();

        handler.Changes.Should().NotContain(change => change.StartsWith("DELETE"));
    }

    [Fact]
    public async Task DeleteFiles_ForASeason_LeavesTheOtherSeasons()
    {
        Handler handler = new(new()
        {
            ["GET queue/details?seriesId=9"] = """[{"seasonNumber":3}]""",
            ["GET series/9"] = """
                {"id":9,"monitored":true,"monitorNewItems":"all",
                 "seasons":[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":true}]}
                """,
            ["PUT series/9"] = "{}",
            ["GET episode?seriesId=9&seasonNumber=2"] = """[{"id":21,"monitored":true},{"id":22,"monitored":true}]""",
            ["PUT episode/monitor"] = "{}",
            ["GET episodefile?seriesId=9"] = """[{"id":1,"seasonNumber":1},{"id":2,"seasonNumber":2},{"id":3,"seasonNumber":2}]""",
            ["DELETE episodefile/bulk"] = "{}"
        });
        handler.After(
            "PUT episode/monitor",
            "GET episode?seriesId=9&seasonNumber=2",
            """[{"id":21,"monitored":false},{"id":22,"monitored":false}]""");

        (await Client(handler).DeleteFilesAsync(Season, CancellationToken.None)).Should().BeTrue();

        handler.Changes.Should().HaveCount(3);
        handler.Changes[0].Should().Contain("""{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false}""")
            .And.Contain("\"monitorNewItems\":\"all\"");
        handler.Changes[1].Should().Contain("""{"episodeIds":[21,22],"monitored":false}""");
        handler.Changes[2].Should().EndWith("""{"episodeFileIds":[2,3]}""");
    }

    [Fact]
    public async Task Playback_ReadsMoviesAndEpisodes()
    {
        Handler handler = new(new()
        {
            ["GET /library/sections"] =
                """<MediaContainer><Directory key="1" type="movie"/><Directory key="2" type="show"/></MediaContainer>""",
            ["GET /library/sections/1/all?type=1&includeGuids=1"] = """
                <MediaContainer><Video addedAt="100" lastViewedAt="200" viewCount="1"><Guid id="tmdb://70"/></Video>
                <Video addedAt="100" viewOffset="79" duration="100" lastViewedAt="300"><Guid id="tmdb://80"/></Video>
                <Video addedAt="100" viewOffset="80" duration="100" lastViewedAt="300"><Guid id="tmdb://81"/></Video></MediaContainer>
                """,
            ["GET /library/sections/2/all?type=2&includeGuids=1"] =
                """<MediaContainer><Directory ratingKey="4"><Guid id="tmdb://90"/></Directory></MediaContainer>""",
            ["GET /library/sections/2/all?type=4"] =
                """<MediaContainer><Video grandparentRatingKey="4" parentIndex="2" index="3" addedAt="1"/></MediaContainer>"""
        });

        PlaybackLibrary library = (await Playback(handler).GetAsync(CancellationToken.None))!;

        library.Movies[70].Should().Equal(new PlaybackItem(Time(100), Time(200), true, false));
        library.Movies[80].Should().Equal(new PlaybackItem(Time(100), Time(300), false, true));
        library.Movies[81].Should().Equal(new PlaybackItem(Time(100), Time(300), false, false));
        library.Episodes[new LibraryEpisode(90, 2, 3)].Should().Equal(new PlaybackItem(Time(1), null, false, false));
        (await Playback(new Handler([])).GetAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Diary_ReadsDatesAndSkipsOtherEntries()
    {
        Handler handler = new(new()
        {
            ["GET /user/rss/"] = """
                <rss xmlns:letterboxd="https://letterboxd.com" xmlns:tmdb="https://themoviedb.org"><channel>
                <item><letterboxd:watchedDate>2026-10-17</letterboxd:watchedDate><tmdb:movieId>70</tmdb:movieId></item>
                <item><title>A list</title></item></channel></rss>
                """
        });

        (await Diary(handler).GetAsync(CancellationToken.None))
            .Should().Equal(new WatchedMovie(70, new DateTimeOffset(2026, 10, 17, 23, 59, 59, TimeSpan.Zero)));
        (await Diary(new Handler([])).GetAsync(CancellationToken.None)).Should().BeNull();
    }

    private static DateTimeOffset Time(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    private static StoredTitlesClient Client(Handler handler)
    {
        return new StoredTitlesClient(
            new HttpClient(handler),
            Options.Create(new RadarrOptions { BaseUrl = "http://radarr", ApiKey = "a" }),
            Options.Create(new SonarrOptions { BaseUrl = "http://sonarr", ApiKey = "b" }),
            NullLogger<StoredTitlesClient>.Instance);
    }

    private static PlexPlaybackClient Playback(Handler handler)
    {
        return new PlexPlaybackClient(
            new HttpClient(handler),
            Options.Create(new PlexOptions { BaseUrl = "http://plex", Token = "t" }),
            NullLogger<PlexPlaybackClient>.Instance);
    }

    private static LetterboxdDiaryClient Diary(Handler handler)
    {
        return new LetterboxdDiaryClient(
            new HttpClient(handler),
            Options.Create(new LetterboxdOptions { DiaryUrl = "http://letterboxd/user/rss/" }),
            NullLogger<LetterboxdDiaryClient>.Instance);
    }

    /// <summary>Answers known requests and fails the others.</summary>
    private sealed class Handler(Dictionary<string, string> responses) : HttpMessageHandler
    {
        private (string Trigger, string Request, string Response)? later;

        public List<string> Changes { get; } = [];

        public void After(string trigger, string request, string response) => later = (trigger, request, response);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string key = $"{request.Method} {request.RequestUri!.PathAndQuery.Replace("/api/v3/", string.Empty)}";
            if (request.Method != HttpMethod.Get)
            {
                string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                Changes.Add($"{key} {body}".TrimEnd());
            }

            HttpResponseMessage response = responses.TryGetValue(key, out string? content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            if (later is { } change && change.Trigger == key)
            {
                responses[change.Request] = change.Response;
            }

            return response;
        }
    }
}
