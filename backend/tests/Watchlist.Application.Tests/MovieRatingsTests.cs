using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class MovieRatingsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");

    private static readonly TmdbEnrichmentSettings Settings =
        new("PL", [119, 1899], TimeSpan.FromDays(1), TimeSpan.FromDays(1));

    [Fact]
    public async Task RefreshAsync_FillsGapsFromNextSourceAndKeepsOlderValues()
    {
        FakeRepository repository = new(
            new StoredMovieRatings(1, new MovieRatings(5, 50, 51, 2.5), "first", Now.AddDays(-4)),
            new StoredMovieRatings(2, new MovieRatings(6, null, null, null), "first", Now.AddDays(-1)));
        FakeSource first = new("first", new() { [1] = new MovieRatings(8, null, null, null) });
        FakeSource second = new("second", new() { [3] = new MovieRatings(7, 70, null, null) });

        await CreateService(repository, first, second).RefreshAsync(CancellationToken.None);

        first.Asked.Should().Equal(1, 3);
        second.Asked.Should().Equal(3);
        repository.Stored[1].Ratings.Should().Be(new MovieRatings(8, 50, 51, 2.5));
        repository.Stored[2].UpdatedAt.Should().Be(Now.AddDays(-1));
        repository.Stored[3].Source.Should().Be("second");
    }

    [Fact]
    public async Task RefreshAsync_WhenFirstSourceFails_UsesNextSource()
    {
        FakeRepository repository = new();
        FakeSource first = new("first", null);
        FakeSource second = new("second", new() { [1] = new MovieRatings(7, 70, null, null) });

        await CreateService(repository, first, second).RefreshAsync(CancellationToken.None);

        second.Asked.Should().Equal(1, 2, 3);
        repository.Stored.Keys.Should().Equal(1);
    }

    [Fact]
    public async Task MdbList_ReadsRatingsAndSendsKeyInQuery()
    {
        RecordingHandler handler = new(
            """
            [{"id":111,"title":"Scarface","ratings":[
               {"source":"imdb","value":8.3},{"source":"tomatoes","value":78},
               {"source":"metacritic","value":65},{"source":"letterboxd","value":8.2},
               {"source":"trakt","value":null}]},
             {"ids":{"tmdb":238},"ratings":[{"source":"metacritic","value":100}]}]
            """);
        MdbListRatingsSource source = new(
            new SingleClientFactory(handler),
            Options.Create(new MdbListOptions { ApiKey = "test-key" }),
            NullLogger<MdbListRatingsSource>.Instance);

        IReadOnlyDictionary<int, MovieRatings>? ratings = await source.GetAsync(
            [new(111, "Scarface", 1983), new(238, "The Godfather", 1972)],
            CancellationToken.None);

        ratings![111].Should().Be(new MovieRatings(8.3, 78, 65, 4.1));
        ratings[238].Should().Be(new MovieRatings(null, null, 100, null));
        handler.Uri!.Query.Should().Be("?apikey=test-key");
        handler.Body.Should().Be("""{"ids":[111,238]}""");
    }

    [Fact]
    public async Task JustWatch_ReadsRatingsOfExactMovieOnly()
    {
        RecordingHandler handler = new(
            """
            {"data":{
              "m0":{"edges":[
                {"node":{"content":{"externalIds":{"tmdbId":"877"},"scoring":{"imdbScore":7.7,"tomatoMeter":98}}}},
                {"node":{"content":{"externalIds":{"tmdbId":"111"},"scoring":{"imdbScore":8.3,"tomatoMeter":78}}}}]},
              "m1":{"edges":[]}}}
            """);

        IReadOnlyDictionary<int, MovieRatings>? ratings = await CreateJustWatch(handler).GetAsync(
            [new(111, "Scarface", 1983), new(2, "Unknown", null)],
            CancellationToken.None);

        ratings.Should().ContainSingle().Which.Should().Be(
            new KeyValuePair<int, MovieRatings>(111, new MovieRatings(8.3, 78, null, null)));
    }

    [Fact]
    public async Task JustWatch_SearchKeepsLinksOfChosenServicesOnly()
    {
        const string Movie =
            """
            {"node":{"content":{"title":"Matrix","originalTitle":"The Matrix","originalReleaseYear":1999,
              "shortDescription":"Opis","runtime":136,"posterUrl":"/poster/1/s332/matrix.jpg",
              "backdrops":[],"genres":[{"shortName":"scf"},{"shortName":"new"}],
              "externalIds":{"tmdbId":"603"},"scoring":{"imdbScore":8.7,"tomatoMeter":null}},
             "offers":[
              {"monetizationType":"FLATRATE","package":{"packageId":8,"clearName":"Netflix"},
               "standardWebURL":"https://www.netflix.com/1","androidUrl":null,"androidTvUrl":null},
              {"monetizationType":"FLATRATE","package":{"packageId":119,"clearName":"Prime"},
               "standardWebURL":"https://app.primevideo.com/1","androidUrl":null,"androidTvUrl":null}]}}
            """;
        RecordingHandler handler = new(
            """{"data":{"owned":{"edges":[MOVIE]},"any":{"edges":[{"node":{}}]}}}""".Replace("MOVIE", Movie, StringComparison.Ordinal));

        IReadOnlyList<StreamingCatalogMovie>? movies = await CreateJustWatch(handler).SearchAsync(
            "matrix",
            "PL",
            [119],
            CancellationToken.None);

        StreamingCatalogMovie movie = movies.Should().ContainSingle().Subject;
        movie.TmdbId.Should().Be(603);
        movie.Genres.Should().Equal("Science Fiction");
        movie.PosterUrl.Should().Be("https://images.justwatch.com/poster/1/s332/matrix.jpg");
        movie.Links.Select(link => link.ProviderName).Should().Equal("Amazon Prime Video");
        handler.Body.Should().Contain("\"packages\":[\"prv\"]");
    }

    [Fact]
    public async Task JustWatch_PopularTitlesNameTheServicesAndLeaveOutCinemas()
    {
        RecordingHandler handler = new(
            """
            {"data":{"popular":{"edges":[{"node":{
              "content":{"title":"Odyseja","originalTitle":"The Odyssey","originalReleaseYear":2026,
                "shortDescription":"Opis","runtime":173,"posterUrl":null,"backdrops":[],"genres":[],
                "externalIds":{"tmdbId":"1368337"},"scoring":{"imdbScore":8.3,"tomatoMeter":94}},
              "offers":[
                {"monetizationType":"CINEMA","package":{"packageId":2194,"clearName":"Helios"},
                 "standardWebURL":"https://helios.pl/1","androidUrl":null,"androidTvUrl":null},
                {"monetizationType":"FLATRATE","package":{"packageId":1773,"clearName":"SkyShowtime"},
                 "standardWebURL":"https://www.skyshowtime.com/1","androidUrl":null,"androidTvUrl":null},
                {"monetizationType":"FLATRATE","package":{"packageId":9001,"clearName":"Sky Showtime Amazon Channel"},
                 "standardWebURL":"https://app.primevideo.com/1","androidUrl":null,"androidTvUrl":null},
                {"monetizationType":"RENT","package":{"packageId":35,"clearName":"Rakuten TV"},
                 "standardWebURL":"https://rakuten.tv/1","androidUrl":null,"androidTvUrl":null},
                {"monetizationType":"BUY","package":{"packageId":35,"clearName":"Rakuten TV"},
                 "standardWebURL":"https://rakuten.tv/1","androidUrl":null,"androidTvUrl":null}]}}]}}}
            """);
        IPopularTitlesClient client = CreateJustWatch(handler);

        IReadOnlyList<PopularTitle>? titles = await client.GetAsync(false, false, "PL", [1773], CancellationToken.None);

        PopularTitle title = titles.Should().ContainSingle().Subject;
        title.Title.TmdbId.Should().Be(1368337);
        title.Title.Links.Should().ContainSingle().Which.ProviderId.Should().Be(1773);
        title.Offers.Subscription.Should().Equal("SkyShowtime");
        title.Offers.RentOrBuy.Should().Equal("Rakuten TV");
        title.Offers.Free.Should().BeEmpty();
        handler.Body.Should().Contain("WEEKLY_POPULARITY").And.Contain("streamingCharts(country: $country");
    }

    [Fact]
    public async Task JustWatch_PopularTitlesAreKeptAndStayAfterFailure()
    {
        SequenceHandler handler = new(
            (HttpStatusCode.OK, """{"data":{"popular":{"edges":[]}}}"""),
            (HttpStatusCode.TooManyRequests, "{}"));
        MovingTimeProvider time = new();
        IPopularTitlesClient client = CreateJustWatch(handler, time);

        (await client.GetAsync(true, true, "PL", [], CancellationToken.None)).Should().BeEmpty();
        (await client.GetAsync(true, true, "PL", [], CancellationToken.None)).Should().BeEmpty();
        handler.Calls.Should().Be(1);
        time.Current += TimeSpan.FromHours(4);
        (await client.GetAsync(true, true, "PL", [], CancellationToken.None)).Should().BeEmpty();
        handler.Calls.Should().Be(2);
        (await client.GetAsync(false, true, "PL", [], CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task JustWatch_WhenRequestFails_ReturnsNull()
    {
        RecordingHandler handler = new("{}", HttpStatusCode.TooManyRequests);

        (await CreateJustWatch(handler).SearchAsync("matrix", "PL", [119], CancellationToken.None))
            .Should().BeNull();
    }

    private static JustWatchCatalogClient CreateJustWatch(HttpMessageHandler handler, TimeProvider? time = null)
    {
        return new JustWatchCatalogClient(
            new SingleClientFactory(handler),
            Options.Create(new JustWatchOptions()),
            Settings,
            time ?? new FixedTimeProvider(),
            NullLogger<JustWatchCatalogClient>.Instance);
    }

    private static MovieRatingsRefreshService CreateService(
        IMovieRatingsRepository repository,
        params IMovieRatingsSource[] sources)
    {
        return new MovieRatingsRefreshService(
            new FakeWatchlist(),
            new FakePlexInventory(),
            repository,
            sources,
            new FixedTimeProvider());
    }

    private sealed class SequenceHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            (HttpStatusCode status, string body) = responses[Math.Min(Calls++, responses.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class MovingTimeProvider : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = Now;

        public override DateTimeOffset GetUtcNow() => Current;
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeWatchlist : IWatchlistReadRepository
    {
        public Task<IReadOnlyList<WatchlistItem>> GetItemsAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<WatchlistItem>>(
                new[] { "1", "2", "bad" }.Select(id => new WatchlistItem(
                    id,
                    MediaType.Movie,
                    WatchlistSource.Letterboxd,
                    id,
                    $"Movie {id}",
                    2000,
                    null,
                    null,
                    null,
                    ReleaseStatus.Released,
                    AvailabilityStatus.NotOnPlex,
                    Now,
                    Now)).ToArray());
        }
    }

    private sealed class FakeSource(string name, Dictionary<int, MovieRatings>? ratings) : IMovieRatingsSource
    {
        public List<int> Asked { get; } = [];

        public string Name => name;

        public bool IsEnabled => true;

        public int BatchSize => 10;

        public Task<IReadOnlyDictionary<int, MovieRatings>?> GetAsync(
            IReadOnlyList<MovieRatingsRequest> movies,
            CancellationToken cancellationToken)
        {
            Asked.AddRange(movies.Select(movie => movie.TmdbId));
            return Task.FromResult<IReadOnlyDictionary<int, MovieRatings>?>(ratings);
        }
    }

    private sealed class FakeRepository(params StoredMovieRatings[] initial) : IMovieRatingsRepository
    {
        public Dictionary<int, StoredMovieRatings> Stored { get; } =
            initial.ToDictionary(entry => entry.TmdbId);

        public Task<IReadOnlyDictionary<int, StoredMovieRatings>> GetAllAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyDictionary<int, StoredMovieRatings>>(
                new Dictionary<int, StoredMovieRatings>(Stored));
        }

        public Task SaveAsync(IReadOnlyList<StoredMovieRatings> ratings, CancellationToken cancellationToken)
        {
            foreach (StoredMovieRatings entry in ratings)
            {
                Stored[entry.TmdbId] = entry;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakePlexInventory : IPlexMovieInventoryRepository
    {
        public Task<IReadOnlyList<PlexMovieDto>> GetMoviesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<PlexMovieDto>>(
            [
                new("a", "Movie 1", 2000, "1", "Filmy", null, null, 1, null),
                new("b", "Movie 3", 2000, "1", "Filmy", null, null, 3, null),
                new("c", "No ID", 2000, "1", "Filmy", null, null, null, null)
            ]);
        }

        public Task<PlexInventoryApplyResult> ApplyMovieInventoryAsync(
            IReadOnlyList<PlexMovieDto> movies,
            IReadOnlySet<string> scannedSectionKeys,
            DateTimeOffset syncTime,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PlexMovieDto>> GetUnmatchedMoviesAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PlexMovieDto?> GetMovieAsync(string ratingKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<WatchlistItemWriteModel>> GetWatchlistMoviesAsync(
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ApplyMatchUpdatesAsync(
            IReadOnlyList<PlexMovieMatchUpdate> updates,
            string completedStatus,
            DateTimeOffset completedAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class RecordingHandler(
        string response,
        HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }
}
