using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

/// <summary>
/// Reads links that open one episode in a streaming app from JustWatch's unofficial GraphQL API.
/// The links are optional: a failure gives no links and is retried later.
/// </summary>
public sealed class JustWatchSeriesLinkClient(
    IHttpClientFactory httpClientFactory,
    IOptions<JustWatchOptions> options,
    TimeProvider timeProvider,
    ILogger<JustWatchSeriesLinkClient> logger) : ISeriesLinkClient
{
    private const string OfferFields =
        """
        offers(country: $country, platform: WEB) {
          monetizationType
          package { packageId clearName }
          standardWebURL
          androidUrl: deeplinkURL(platform: ANDROID)
          androidTvUrl: deeplinkURL(platform: ANDROID_TV)
        }
        """;

    private const string ShowQuery =
        $$"""
        query FindShow($country: Country!, $filter: TitleFilter) {
          popularTitles(country: $country, filter: $filter, first: 5) {
            edges {
              node {
                ... on Show {
                  content(country: $country, language: "en") { externalIds { tmdbId } }
                  seasons { id content(country: $country, language: "en") { seasonNumber } }
                  {{OfferFields}}
                }
              }
            }
          }
        }
        """;

    private const string SeasonQuery =
        $$"""
        query GetSeason($country: Country!, $id: ID!) {
          node(id: $id) {
            ... on Season {
              episodes {
                content(country: $country, language: "en") { episodeNumber }
                {{OfferFields}}
              }
            }
          }
        }
        """;

    private readonly ConcurrentDictionary<string, CacheEntry> cache = new();
    private long retryAfterUtcTicks;

    public async Task<IReadOnlyList<StreamingLink>> GetSeriesLinksAsync(
        StreamingLinkRequest request,
        int? seasonNumber,
        int? episodeNumber,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = timeProvider.GetUtcNow();
        string cacheKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{request.Region}:{request.TmdbId}:{seasonNumber}:{episodeNumber}:{string.Join(',', request.OwnedProviderIds)}");
        if (cache.TryGetValue(cacheKey, out CacheEntry? cached) && cached.ExpiresAt > now)
        {
            return cached.Links;
        }

        if (!options.Value.Enabled || now.UtcTicks < Interlocked.Read(ref retryAfterUtcTicks))
        {
            return [];
        }

        try
        {
            IReadOnlyList<StreamingLink> links =
                await ReadLinksAsync(request, seasonNumber, episodeNumber, cancellationToken);
            cache[cacheKey] = new CacheEntry(links, now + options.Value.CacheLifetime);
            return links;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException
            or KeyNotFoundException)
        {
            Interlocked.Exchange(ref retryAfterUtcTicks, (now + options.Value.FailureBackoff).UtcTicks);
            logger.LogWarning(
                "JustWatch series links are unavailable ({ErrorType}).",
                exception.GetType().Name);
            return [];
        }
    }

    private async Task<IReadOnlyList<StreamingLink>> ReadLinksAsync(
        StreamingLinkRequest request,
        int? seasonNumber,
        int? episodeNumber,
        CancellationToken cancellationToken)
    {
        foreach (string title in request.Titles.Where(title => !string.IsNullOrWhiteSpace(title)))
        {
            using JsonDocument shows = await PostAsync(
                ShowQuery,
                new
                {
                    country = request.Region,
                    filter = new { searchQuery = title, objectTypes = new[] { "SHOW" } }
                },
                cancellationToken);
            foreach (JsonElement edge in shows.RootElement.GetProperty("data")
                .GetProperty("popularTitles")
                .GetProperty("edges")
                .EnumerateArray())
            {
                JsonElement show = edge.GetProperty("node");
                if (!HasTmdbId(show, request.TmdbId))
                {
                    continue;
                }

                string? seasonId = show.GetProperty("seasons").EnumerateArray()
                    .Where(season => NumberIs(season, "seasonNumber", seasonNumber))
                    .Select(season => season.GetProperty("id").GetString())
                    .FirstOrDefault();
                return await ReadEpisodeLinksAsync(request, seasonId, episodeNumber, cancellationToken)
                    ?? JustWatchStreamingLinkClient.ToLinks(show.GetProperty("offers"), request.OwnedProviderIds);
            }
        }

        return [];
    }

    /// <summary>Returns null when JustWatch does not know the episode, so the series link is used.</summary>
    private async Task<IReadOnlyList<StreamingLink>?> ReadEpisodeLinksAsync(
        StreamingLinkRequest request,
        string? seasonId,
        int? episodeNumber,
        CancellationToken cancellationToken)
    {
        if (seasonId is null || episodeNumber is null)
        {
            return null;
        }

        using JsonDocument season = await PostAsync(
            SeasonQuery,
            new { country = request.Region, id = seasonId },
            cancellationToken);
        foreach (JsonElement episode in season.RootElement.GetProperty("data")
            .GetProperty("node")
            .GetProperty("episodes")
            .EnumerateArray())
        {
            if (NumberIs(episode, "episodeNumber", episodeNumber))
            {
                return JustWatchStreamingLinkClient.ToLinks(episode.GetProperty("offers"), request.OwnedProviderIds);
            }
        }

        return null;
    }

    private async Task<JsonDocument> PostAsync(string query, object variables, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await httpClientFactory
            .CreateClient(JustWatchStreamingLinkClient.HttpClientName)
            .PostAsJsonAsync(options.Value.GraphQlUrl, new { query, variables }, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static bool HasTmdbId(JsonElement show, int tmdbId)
    {
        return show.GetProperty("content").TryGetProperty("externalIds", out JsonElement ids)
            && ids.ValueKind == JsonValueKind.Object
            && ids.TryGetProperty("tmdbId", out JsonElement id)
            && id.ValueKind == JsonValueKind.String
            && string.Equals(id.GetString(), tmdbId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static bool NumberIs(JsonElement element, string name, int? expected)
    {
        return element.GetProperty("content").TryGetProperty(name, out JsonElement number)
            && number.ValueKind == JsonValueKind.Number
            && number.GetInt32() == expected;
    }

    private sealed record CacheEntry(IReadOnlyList<StreamingLink> Links, DateTimeOffset ExpiresAt);
}
