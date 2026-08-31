using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace Watchlist.Api.Tests;

public sealed class TraktIntegrationApiTests
{
    private const string SyncKey = "trakt-api-test-key";

    [Theory]
    [InlineData("POST", "/api/integrations/trakt/device/start", null)]
    [InlineData("POST", "/api/integrations/trakt/device/start", "wrong-key")]
    [InlineData("POST", "/api/integrations/trakt/device/start", SyncKey)]
    [InlineData("GET", "/api/integrations/trakt/status", null)]
    [InlineData("GET", "/api/integrations/trakt/status", "wrong-key")]
    [InlineData("GET", "/api/integrations/trakt/status", SyncKey)]
    [InlineData("DELETE", "/api/integrations/trakt/connection", null)]
    [InlineData("DELETE", "/api/integrations/trakt/connection", "wrong-key")]
    [InlineData("DELETE", "/api/integrations/trakt/connection", SyncKey)]
    public async Task FormerTraktRoute_AlwaysReturnsStableGoneWithoutBoundaryCall(
        string method,
        string path,
        string? suppliedKey)
    {
        int boundaryCalls = 0;
        using SeededApiFactory factory = new(
            syncApiKey: SyncKey,
            traktBoundaryInvoked: () => boundaryCalls++);
        HttpClient client = factory.CreateClient();
        using HttpRequestMessage request = new(new HttpMethod(method), path);
        if (suppliedKey is not null)
        {
            request.Headers.Add("X-Watchlist-Sync-Key", suppliedKey);
        }

        HttpResponseMessage response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Gone);
        using JsonDocument document = await ReadJsonAsync(response);
        JsonElement root = document.RootElement;
        root.EnumerateObject().Select(property => property.Name).Should().Equal("code", "error");
        root.GetProperty("code").GetString().Should().Be("trakt_integration_retired");
        root.GetProperty("error").GetString().Should().Be("The Trakt integration is retired.");
        string body = await response.Content.ReadAsStringAsync();
        body.Should().NotContainEquivalentOf("token");
        body.Should().NotContainEquivalentOf("title");
        boundaryCalls.Should().Be(0);
    }

    [Fact]
    public async Task UnrelatedIntegrationRoute_IsNotShadowedByTraktRetirement()
    {
        using SeededApiFactory factory = new(syncApiKey: SyncKey);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(
            "/api/integrations/not-trakt/status");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        Stream stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }
}
