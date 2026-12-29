using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Watchlist.Application;

namespace Watchlist.Api.Tests;

public sealed class PopularTitlesApiTests
{
    [Fact]
    public async Task Popular_ReturnsRankingWithKnownItemsAndServices()
    {
        using SeededApiFactory factory = new();

        JsonElement popular = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/popular");

        JsonElement[] movies = popular.GetProperty("movies").EnumerateArray().ToArray();
        movies.Select(item => item.GetProperty("id").GetString())
            .Should().Equal("vod-movie-1368337", "plex-movie-bond-1");
        movies.Should().OnlyContain(item =>
            item.GetProperty("offers").GetProperty("rentOrBuy")[0].GetString() == "Rakuten TV");
        JsonElement series = popular.GetProperty("series").EnumerateArray().Should().ContainSingle().Subject;
        series.GetProperty("id").GetString().Should().Be("vod-tv-700");
        series.GetProperty("mediaType").GetString().Should().Be("tv");
        series.GetProperty("libraryMembership").GetString().Should().Be("not_on_watchlist");
    }

    [Fact]
    public async Task Popular_WhenRankingCannotBeRead_ReturnsServiceUnavailable()
    {
        using SeededApiFactory factory = new();
        HttpClient client = factory.CreateClient();
        ((SeededPopularTitlesClient)factory.Services.GetRequiredService<IPopularTitlesClient>()).IsAvailable = false;

        (await client.GetAsync("/api/popular")).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Items_DoNotCarryOffers()
    {
        using SeededApiFactory factory = new();

        JsonElement[] items = (await factory.CreateClient()
            .GetFromJsonAsync<JsonElement[]>("/api/search?query=matrix"))!;

        items.Any(item => item.TryGetProperty("offers", out _)).Should().BeFalse();
    }
}
