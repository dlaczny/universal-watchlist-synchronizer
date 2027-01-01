using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class WatchedCleanupClientTests
{
    private static readonly StoredTitle Movie = new(7, 33, 70, null, "Movie", 5);
    private static readonly StoredTitle Episode = new(9, 2, 90, 2, "Show S2E1E2", 8) { Episodes = [1, 2] };

    [Fact]
    public async Task GetAsync_ReadsSizesAndTheDiskOfTheLibrary()
    {
        Handler handler = new(new()
        {
            ["GET movie"] = """
                [{"id":7,"tmdbId":70,"title":"Movie","hasFile":true,"sizeOnDisk":5,"movieFile":{"id":33},"path":"/media/Movies/Movie"},
                 {"id":8,"tmdbId":80,"title":"Missing","hasFile":false,"added":"2026-09-12T09:46:24Z","sizeOnDisk":0,"path":"/media/Movies/Missing"}]
                """,
            ["GET diskspace"] = """
                [{"path":"/","freeSpace":1,"totalSpace":2},{"path":"/media","freeSpace":30,"totalSpace":100}]
                """,
            ["GET series"] = """
                [{"id":9,"tmdbId":90,"title":"Show","statistics":{"sizeOnDisk":12}},
                 {"id":10,"tmdbId":91,"title":"Empty","statistics":{"sizeOnDisk":0}}]
                """,
            ["GET episode?seriesId=9"] = """
                [{"id":20,"seasonNumber":0,"episodeNumber":1,"episodeFileId":1},
                 {"id":22,"seasonNumber":2,"episodeNumber":2,"episodeFileId":2},
                 {"id":21,"seasonNumber":2,"episodeNumber":1,"episodeFileId":2},
                 {"id":23,"seasonNumber":2,"episodeNumber":3,"episodeFileId":0}]
                """,
            ["GET episodefile?seriesId=9"] = """[{"id":1,"size":4},{"id":2,"size":8}]"""
        });

        StoredTitles stored = (await Client(handler).GetAsync(CancellationToken.None))!;

        (stored.TotalBytes, stored.FreeBytes).Should().Be((100, 30));
        stored.Titles.Should().BeEquivalentTo([Movie, Episode]);
        stored.MissingMovies.Should().Equal(
            new MovieWithoutFile(8, 80, "Missing", new DateTimeOffset(2026, 9, 12, 9, 46, 24, TimeSpan.Zero)));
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
    public async Task CanDownloadAgain_ForAnEpisode_CountsItsReleasesAndWholeSeasons()
    {
        string Release(string title, bool full, int season, string episodes) => $$"""
            {"title":"{{title}}","mappedSeriesId":9,"mappedSeasonNumber":{{season}},"fullSeason":{{(full ? "true" : "false")}},
             "mappedEpisodeNumbers":[{{episodes}}],"protocol":"torrent","seeders":50,"rejections":[]}
            """;
        Handler Handler(params string[] releases) => new(new()
        {
            ["GET release?seriesId=9&seasonNumber=2"] = $"[{string.Join(',', releases)}]"
        });

        (await Client(Handler(Release("A", true, 2, ""), Release("B", false, 2, "1"), Release("C", true, 1, "")))
            .CanDownloadAgainAsync(Episode, CancellationToken.None)).Should().BeFalse();
        Handler good = Handler(Release("A", true, 2, ""), Release("B", false, 2, "1,2"));
        StoredTitlesClient client = Client(good);
        (await client.CanDownloadAgainAsync(Episode, CancellationToken.None)).Should().BeTrue();
        (await client.CanDownloadAgainAsync(Episode, CancellationToken.None)).Should().BeTrue();
        good.Reads.Should().Be(1);
    }

    [Theory]
    [InlineData("[]", 33, true)]
    [InlineData("""[{"movieId":7}]""", 33, false)]
    [InlineData("[]", 34, false)]
    public async Task DeleteFiles_ForAMovie_RemovesItFromRadarrUnlessItChanged(string queue, int fileId, bool expected)
    {
        Handler handler = new(new()
        {
            ["GET queue/details?movieId=7"] = queue,
            ["GET movie/7"] = $$"""{"id":7,"tmdbId":70,"movieFile":{"id":{{fileId}} } }""",
            ["DELETE movie/7?deleteFiles=true&addImportExclusion=false"] = "{}"
        });

        (await Client(handler).DeleteFilesAsync(Movie, false, CancellationToken.None)).Should().Be(expected);

        handler.Changes.Should().HaveCount(expected ? 1 : 0);
    }

    [Theory]
    [InlineData("[]", false, true)]
    [InlineData("""[{"movieId":8}]""", false, false)]
    [InlineData("[]", true, false)]
    public async Task RemoveMissing_NeverTouchesFilesOrDownloads(string queue, bool hasFile, bool expected)
    {
        Handler handler = new(new()
        {
            ["GET queue/details?movieId=8"] = queue,
            ["GET movie/8"] = $$"""{"id":8,"tmdbId":80,"hasFile":{{(hasFile ? "true" : "false")}}}""",
            ["DELETE movie/8?deleteFiles=false&addImportExclusion=false"] = "{}"
        });

        (await Client(handler).RemoveMissingAsync(
            new MovieWithoutFile(8, 80, "Missing", default), CancellationToken.None)).Should().Be(expected);

        handler.Changes.Should().HaveCount(expected ? 1 : 0);
    }

    [Theory]
    [InlineData("""[{"seasonNumber":3}]""", true, true)]
    [InlineData("""[{"seasonNumber":2}]""", true, false)]
    [InlineData("[]", false, false)]
    public async Task DeleteFiles_ForAnEpisode_StopsMonitoringFirst(string queue, bool saves, bool expected)
    {
        string Episodes(bool monitored) => $$"""
            [{"id":21,"episodeNumber":1,"episodeFileId":2,"monitored":{{(monitored ? "true" : "false")}}},
             {"id":22,"episodeNumber":2,"episodeFileId":2,"monitored":{{(monitored ? "true" : "false")}}},
             {"id":23,"episodeNumber":3,"episodeFileId":3,"monitored":true}]
            """;
        Handler handler = new(new()
        {
            ["GET queue/details?seriesId=9"] = queue,
            ["GET episode?seriesId=9&seasonNumber=2"] = Episodes(true),
            ["PUT episode/monitor"] = "{}",
            ["DELETE episodefile/2"] = "{}"
        });
        handler.After("PUT episode/monitor", "GET episode?seriesId=9&seasonNumber=2", Episodes(!saves));

        (await Client(handler).DeleteFilesAsync(Episode, false, CancellationToken.None)).Should().Be(expected);

        handler.Changes.Contains("DELETE episodefile/2").Should().Be(expected);
        if (expected)
        {
            handler.Changes[0].Should().Contain("""{"episodeIds":[21,22],"monitored":false}""");
        }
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
                <Video title="Film" addedAt="100" viewOffset="79" duration="100" lastViewedAt="300"><Guid id="tmdb://80"/></Video>
                <Video addedAt="100" viewOffset="80" duration="100" lastViewedAt="300"><Guid id="tmdb://81"/></Video></MediaContainer>
                """,
            ["GET /library/sections/2/all?type=2&includeGuids=1"] =
                """<MediaContainer><Directory ratingKey="4"><Guid id="tmdb://90"/></Directory></MediaContainer>""",
            ["GET /library/sections/2/all?type=4"] =
                """<MediaContainer><Video grandparentRatingKey="4" parentIndex="2" index="3" addedAt="1"/></MediaContainer>"""
        });

        PlaybackLibrary library = (await Playback(handler).GetAsync(CancellationToken.None))!;

        library.Movies[70].Should().Equal(new PlaybackItem(Time(100), Time(200), true, false));
        library.Movies[80].Should().Equal(
            new PlaybackItem(Time(100), Time(300), false, true) { Title = "Film", Stop = new PlaybackStop("Film", 79, 100) });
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
                <item><pubDate>Mon, 28 Dec 2026 11:12:42 +1300</pubDate><letterboxd:watchedDate>2026-12-01</letterboxd:watchedDate><tmdb:movieId>71</tmdb:movieId></item>
                <item><title>A list</title></item></channel></rss>
                """
        });

        (await Diary(handler).GetAsync(CancellationToken.None))
            .Should().Equal(
                new WatchedMovie(70, new DateTimeOffset(2026, 10, 17, 23, 59, 59, TimeSpan.Zero)),
                new WatchedMovie(71, new DateTimeOffset(2026, 12, 27, 22, 12, 42, TimeSpan.Zero)));
        (await Diary(new Handler([])).GetAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task DiaryEntries_KeepTheirIdWhenAReviewIsAdded()
    {
        Handler handler = new(new()
        {
            ["GET /user/rss/"] = """
                <rss xmlns:letterboxd="https://letterboxd.com" xmlns:tmdb="https://themoviedb.org"><channel>
                <item><guid isPermaLink="false">letterboxd-watch-5</guid><pubDate>Mon, 28 Dec 2026 11:12:42 +1300</pubDate><letterboxd:watchedDate>2026-12-27</letterboxd:watchedDate><letterboxd:rewatch>No</letterboxd:rewatch><letterboxd:filmTitle>Film</letterboxd:filmTitle><letterboxd:memberRating>3.5</letterboxd:memberRating><tmdb:movieId>70</tmdb:movieId></item>
                <item><guid isPermaLink="false">letterboxd-review-6</guid><letterboxd:watchedDate>2026-12-01</letterboxd:watchedDate><letterboxd:rewatch>Yes</letterboxd:rewatch><tmdb:movieId>71</tmdb:movieId></item>
                </channel></rss>
                """
        });

        (await Diary(handler).GetEntriesAsync(CancellationToken.None)).Should().Equal(
            new DiaryEntry("5", 70, new(2026, 12, 27), new(2026, 12, 27, 22, 12, 42, TimeSpan.Zero), false) { Title = "Film", Rated = true, Rating = 7 },
            new DiaryEntry("6", 71, new(2026, 12, 1), null, true));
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

        public int Reads { get; private set; }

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
            else
            {
                Reads++;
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
