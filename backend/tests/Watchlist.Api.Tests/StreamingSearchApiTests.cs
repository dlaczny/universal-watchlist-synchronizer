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

    private static async Task<IEnumerable<int>> GetSelectedAsync(HttpClient client)
    {
        JsonElement[] services = (await client.GetFromJsonAsync<JsonElement[]>(ServicesPath))!;
        return services
            .Where(service => service.GetProperty("selected").GetBoolean())
            .Select(service => service.GetProperty("providerId").GetInt32());
    }
}
