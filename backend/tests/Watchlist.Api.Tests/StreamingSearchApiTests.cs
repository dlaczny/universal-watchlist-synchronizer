using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace Watchlist.Api.Tests;

public sealed class StreamingSearchApiTests
{
    private const string ServicesPath = "/api/settings/streaming-services";

    [Fact]
    public async Task Search_ReturnsStreamingMoviesAndKnownItemsWithoutUnrelatedTitles()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        JsonElement[] items = (await client.GetFromJsonAsync<JsonElement[]>("/api/search?query=MATRIX"))!;

        items.Select(item => item.GetProperty("id").GetString())
            .Should().Equal("vod-movie-603", "plex-movie-bond-1");
        JsonElement movie = items[0];
        movie.GetProperty("libraryMembership").GetString().Should().Be("not_on_watchlist");
        movie.GetProperty("ownedServiceAvailability")[0].GetString().Should().Be("Amazon Prime Video");
        movie.GetProperty("streamingLinks")[0].GetProperty("webUrl").GetString()
            .Should().Be("https://app.primevideo.com/1");
        movie.GetProperty("ratings").GetProperty("rottenTomatoes").GetInt32().Should().Be(83);
        items[1].GetProperty("ratings").GetProperty("letterboxd").GetDouble().Should().Be(3.6);
        items[1].GetProperty("moods").EnumerateArray().Select(mood => mood.GetString())
            .Should().Contain("true_story");
        items[1].GetProperty("saga").GetProperty("releaseDate").GetString().Should().Be("1962-10-07");
    }

    [Fact]
    public async Task Search_WhenServiceIsNotChosen_LeavesOutItsMovies()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage saved = await client.PutAsJsonAsync(ServicesPath, new { providerIds = new[] { 1899 } });
        JsonElement[] items = (await client.GetFromJsonAsync<JsonElement[]>("/api/search?query=matrix"))!;

        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        items.Select(item => item.GetProperty("id").GetString()).Should().Equal("plex-movie-bond-1");
    }

    [Theory]
    [InlineData("/api/search?query=a", HttpStatusCode.BadRequest)]
    [InlineData("/api/search", HttpStatusCode.BadRequest)]
    [InlineData("/api/search?query=awaria", HttpStatusCode.ServiceUnavailable)]
    public async Task Search_WhenNotPossible_ReturnsError(string path, HttpStatusCode expected)
    {
        using SeededApiFactory factory = new();

        HttpResponseMessage response = await factory.CreateClient().GetAsync(path);

        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task StreamingServices_StartFromConfigurationAndKeepTheChoice()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        (await GetSelectedAsync(client)).Should().BeEquivalentTo([1899, 119, 1773, 283]);
        await client.PutAsJsonAsync(ServicesPath, new { providerIds = new[] { 8, 119 } });
        (await GetSelectedAsync(client)).Should().BeEquivalentTo([8, 119]);

        HttpResponseMessage unknown = await client.PutAsJsonAsync(ServicesPath, new { providerIds = new[] { 1 } });
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetSelectedAsync(client)).Should().BeEquivalentTo([8, 119]);
    }

    [Fact]
    public async Task SearchEverywhere_ReturnsAnyMovieAndKnownItems()
    {
        using SeededApiFactory factory = new();

        JsonElement[] items = (await factory.CreateClient()
            .GetFromJsonAsync<JsonElement[]>("/api/search?query=film&scope=everywhere"))!;

        items.Select(item => item.GetProperty("id").GetString())
            .Should().Equal("tmdb-movie-5", "plex-movie-bond-1");
        items[0].GetProperty("libraryMembership").GetString().Should().Be("not_on_watchlist");
        items[0].GetProperty("streamingLinks").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("dr. no")]
    [InlineData("Doktor No")]
    public async Task SearchEverywhere_PutsExactTitleFirst(string query)
    {
        using SeededApiFactory factory = new();

        JsonElement[] items = (await factory.CreateClient()
            .GetFromJsonAsync<JsonElement[]>($"/api/search?query={query}&scope=everywhere"))!;

        items[0].GetProperty("id").GetString().Should().Be("plex-movie-bond-1");
    }

    [Fact]
    public async Task RequestStatus_WhenRadarrIsNotConfigured_SaysSo()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        (await client.GetFromJsonAsync<JsonElement>("/api/requests/movies/5"))
            .GetProperty("status").GetString().Should().Be("not_configured");
        (await client.GetAsync("/api/requests/movies/0")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RequestMovie_WhenRadarrIsNotConfigured_SaysSo()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync("/api/requests/movies", new { tmdbId = 5 });
        HttpResponseMessage invalid = await client.PostAsJsonAsync("/api/requests/movies", new { tmdbId = 0 });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("status").GetString().Should().Be("not_configured");
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<IEnumerable<int>> GetSelectedAsync(HttpClient client)
    {
        JsonElement[] services = (await client.GetFromJsonAsync<JsonElement[]>(ServicesPath))!;
        return services
            .Where(service => service.GetProperty("selected").GetBoolean())
            .Select(service => service.GetProperty("providerId").GetInt32());
    }
}
