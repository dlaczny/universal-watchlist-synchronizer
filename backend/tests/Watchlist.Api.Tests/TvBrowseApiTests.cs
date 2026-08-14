using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace Watchlist.Api.Tests;

public sealed class TvBrowseApiTests
{
    [Theory]
    [InlineData("/api/watchlist?collection=tv", "active")]
    [InlineData("/api/watchlist?collection=tv&state=active", "active")]
    [InlineData("/api/watchlist?collection=tv&state=caught_up", "caught_up")]
    [InlineData("/api/watchlist?collection=tv&state=retired", "retired_terminal")]
    public async Task BrowseTv_ReturnsPublishedTvState(string path, string expectedLifecycle)
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument body = JsonDocument.Parse(json);
        JsonElement item = body.RootElement.EnumerateArray().Single();
        item.GetProperty("source").GetString().Should().Be("scrob");
        item.GetProperty("sourceId").GetString().Should().Be(item.GetProperty("id")
            .GetString()!["tv-tmdb-".Length..]);
        item.GetProperty("availabilityStatus").GetString().Should().Be("unknown_match");
        JsonElement tv = item.GetProperty("tv");
        tv.GetProperty("contractVersion").GetInt32().Should().Be(3);
        tv.GetProperty("lifecycleState").GetString().Should().Be(expectedLifecycle);
        tv.GetProperty("sourceStatus").GetString().Should().Be("returning_series");
        tv.GetProperty("sourceMembership").GetProperty("scrobWatchlist")
            .GetBoolean().Should().Be(expectedLifecycle == "active");
        if (expectedLifecycle == "active")
        {
            item.GetProperty("id").GetString().Should().Be("tv-tmdb-456");
        }
        item.GetProperty("posterUrl").GetString().Should().Be("/api/images/tmdb/w500/poster.png");
        item.GetProperty("tv").GetProperty("availability").GetProperty("offers")[0]
            .GetProperty("logoUrl").GetString().Should().Be("/api/images/tmdb/w500/logo%2Fprivate.png");
        AssertNoLegacyTraktFields(json);
    }

    [Fact]
    public async Task BrowseAll_ReturnsMoviesAndActiveTv_AndMovieOmitsTvObject()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/watchlist?collection=all");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.EnumerateArray().Should().Contain(item =>
            item.GetProperty("id").GetString() == "tv-tmdb-456");
        JsonElement movie = body.RootElement.EnumerateArray().First(item =>
            item.GetProperty("mediaType").GetString() == "movie");
        movie.TryGetProperty("tv", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("/api/watchlist?collection=movie&state=active")]
    [InlineData("/api/watchlist?collection=all&state=active")]
    [InlineData("/api/watchlist?collection=tv&state=source_removed")]
    public async Task Browse_WhenTvStateIsInvalid_ReturnsBadRequest(string path)
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Invalid TV state.");
    }

    [Theory]
    [InlineData("/api/watchlist/tv-tmdb-456", HttpStatusCode.OK)]
    [InlineData("/api/watchlist/tv-tmdb-missing", HttpStatusCode.NotFound)]
    [InlineData("/api/watchlist/legacy-tv", HttpStatusCode.NotFound)]
    public async Task GetTvDetail_OnlyReadsPublishedTvGeneration(string path, HttpStatusCode expectedStatus)
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(path);

        response.StatusCode.Should().Be(expectedStatus);
        if (expectedStatus == HttpStatusCode.OK)
        {
            string json = await response.Content.ReadAsStringAsync();
            using JsonDocument body = JsonDocument.Parse(json);
            JsonElement tv = body.RootElement.GetProperty("tv");
            tv.GetProperty("destinations")
                .GetProperty("sonarrState").GetString().Should().Be("unknown");
            tv.GetProperty("seasons")[0].GetProperty("episodes")[0]
                .GetProperty("tmdbEpisodeId").GetInt32().Should().Be(601);
            AssertNoLegacyTraktFields(json);
        }
    }

    [Theory]
    [InlineData("/api/watchlist?collection=tv")]
    [InlineData("/api/watchlist?collection=tv&availability=plex")]
    [InlineData("/api/watchlist/tv-tmdb-456")]
    public async Task PublicTvRead_WhenCurrentGenerationIsSchemaV2_FailsClosed(string path)
    {
        using SeededApiFactory factory = new(serveLegacyTvGeneration: true);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(path);
        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument body = JsonDocument.Parse(json);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.RootElement.GetProperty("code").GetString()
            .Should().Be("tv_schema_v3_generation_required");
        AssertNoLegacyTraktFields(json);
    }

    [Theory]
    [InlineData("/api/watchlist/tv-tmdb-")]
    [InlineData("/api/watchlist/tv-tmdb-garbage")]
    [InlineData("/api/watchlist/tv-tmdb-0")]
    [InlineData("/api/watchlist/tv-tmdb--1")]
    [InlineData("/api/watchlist/tv-tmdb-01")]
    [InlineData("/api/watchlist/tv-tmdb-2147483648")]
    public async Task TvDetail_NoncanonicalId_ReturnsNotFoundBeforeSchemaV2GenerationLoad(
        string path)
    {
        using SeededApiFactory factory = new(serveLegacyTvGeneration: true);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static void AssertNoLegacyTraktFields(string json)
    {
        string[] forbidden = ["traktId", "traktEpisodeId", "traktStatus", "inTraktWatchlist"];
        foreach (string field in forbidden)
        {
            json.Contains(field, StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        }
    }
}
