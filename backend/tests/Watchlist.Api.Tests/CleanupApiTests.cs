using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Watchlist.Application;

namespace Watchlist.Api.Tests;

public sealed class CleanupApiTests
{
    [Fact]
    public async Task Cleanup_ShowsScheduledTitlesUntilTheyAreKept()
    {
        using SeededApiFactory factory = new();
        InMemoryCleanupRepository repository =
            (InMemoryCleanupRepository)factory.Services.GetRequiredService<IWatchedCleanupRepository>();
        HttpClient client = factory.CreateClient();
        JsonElement movie = (await client.GetFromJsonAsync<JsonElement[]>("/api/watchlist?collection=movie"))!
            .First(item => item.GetProperty("tmdbId").ValueKind == JsonValueKind.Number);
        int tmdbId = movie.GetProperty("tmdbId").GetInt32();
        DateTimeOffset noticedAt = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        repository.State = repository.State with
        {
            Scheduled =
            [
                new ScheduledRemoval($"movie:{tmdbId}", "Movie", 5, noticedAt),
                new ScheduledRemoval("season:99999:2", "Unknown", 6, noticedAt),
                new ScheduledRemoval("movie:99998", "Not announced", 7, null)
            ]
        };

        JsonElement before = await client.GetFromJsonAsync<JsonElement>("/api/cleanup");
        HttpResponseMessage saved = await client.PutAsJsonAsync(
            "/api/cleanup/kept", new { mediaType = "movie", tmdbId, kept = true });
        await client.PutAsJsonAsync("/api/cleanup/kept", new { mediaType = "tv", tmdbId = 99999, kept = true });
        JsonElement after = await client.GetFromJsonAsync<JsonElement>("/api/cleanup");

        before.GetProperty("enabled").GetBoolean().Should().BeFalse();
        JsonElement[] scheduled = before.GetProperty("scheduled").EnumerateArray().ToArray();
        scheduled.Should().HaveCount(2);
        scheduled[0].GetProperty("item").GetProperty("id").GetString().Should().Be(movie.GetProperty("id").GetString());
        scheduled[0].GetProperty("removeAt").GetDateTimeOffset().Should().Be(noticedAt.AddDays(7));
        scheduled[1].GetProperty("keepKey").GetString().Should().Be("series:99999");
        scheduled[1].GetProperty("item").ValueKind.Should().Be(JsonValueKind.Null);
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        after.GetProperty("scheduled").GetArrayLength().Should().Be(0);
        after.GetProperty("kept").EnumerateArray().Select(key => key.GetString())
            .Should().BeEquivalentTo($"movie:{tmdbId}", "series:99999");
    }

    [Theory]
    [InlineData("movie", 0)]
    [InlineData("show", 5)]
    public async Task Kept_RejectsUnknownTitles(string mediaType, int tmdbId)
    {
        using SeededApiFactory factory = new();

        HttpResponseMessage response = await factory.CreateClient().PutAsJsonAsync(
            "/api/cleanup/kept", new { mediaType, tmdbId, kept = true });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
