using System.Net;
using System.Text.Json;
using FluentAssertions;
using Watchlist.Application;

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

    [Theory]
    [InlineData("POST", "/api/integrations/trakt/device/start", "userCode")]
    [InlineData("GET", "/api/integrations/trakt/status", "status")]
    [InlineData("DELETE", "/api/integrations/trakt/connection", "status")]
    public async Task EnabledTraktRoute_RequiresSyncKeyAndCallsTheConnection(
        string method,
        string path,
        string expectedProperty)
    {
        int boundaryCalls = 0;
        using SeededApiFactory factory = new(
            syncApiKey: SyncKey,
            traktBoundaryInvoked: () => boundaryCalls++,
            traktEnabled: true);
        HttpClient client = factory.CreateClient();

        using HttpRequestMessage anonymous = new(new HttpMethod(method), path);
        (await client.SendAsync(anonymous)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        boundaryCalls.Should().Be(0);

        using HttpRequestMessage authorized = new(new HttpMethod(method), path);
        authorized.Headers.Add("X-Watchlist-Sync-Key", SyncKey);
        HttpResponseMessage response = await client.SendAsync(authorized);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using JsonDocument document = await ReadJsonAsync(response);
        document.RootElement.TryGetProperty(expectedProperty, out _).Should().BeTrue();
        boundaryCalls.Should().Be(1);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Conflict, "trakt_connection_pending")]
    [InlineData(false, HttpStatusCode.ServiceUnavailable, "trakt_unavailable")]
    public async Task EnabledStartRoute_MapsKnownFailures(
        bool alreadyPending,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Exception failure = alreadyPending
            ? new TraktConnectionPendingException()
            : new TraktUnavailableException();
        using SeededApiFactory factory = new(traktStartException: failure, traktEnabled: true);

        HttpResponseMessage response = await factory.CreateClient()
            .PostAsync("/api/integrations/trakt/device/start", content: null);

        response.StatusCode.Should().Be(expectedStatus);
        using JsonDocument document = await ReadJsonAsync(response);
        document.RootElement.GetProperty("code").GetString().Should().Be(expectedCode);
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
