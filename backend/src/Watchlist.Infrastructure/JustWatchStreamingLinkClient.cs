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
/// Reads per-title app links from JustWatch's unofficial GraphQL API. The links are
/// optional: every failure is reported as "unknown" and never fails a sync.
/// </summary>
public sealed class JustWatchStreamingLinkClient(
    IHttpClientFactory httpClientFactory,
    IOptions<JustWatchOptions> options,
    TimeProvider timeProvider,
    ILogger<JustWatchStreamingLinkClient> logger) : IStreamingLinkClient
{
    public const string HttpClientName = "justwatch";

    private const string Query =
        """
        query GetMovieLinks($country: Country!, $filter: TitleFilter) {
          popularTitles(country: $country, filter: $filter, first: 5) {
            edges {
              node {
                ... on Movie {
                  content(country: $country, language: "en") {
                    externalIds { tmdbId }
                  }
                  offers(country: $country, platform: WEB) {
                    monetizationType
                    package { packageId clearName }
                    standardWebURL
                    androidUrl: deeplinkURL(platform: ANDROID)
                    androidTvUrl: deeplinkURL(platform: ANDROID_TV)
                  }
                }
              }
            }
          }
        }
        """;

    private readonly ConcurrentDictionary<string, CacheEntry> cache = new();
    private long retryAfterUtcTicks;

    public async Task<IReadOnlyList<StreamingLink>?> GetMovieLinksAsync(
        StreamingLinkRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        JustWatchOptions settings = options.Value;
        if (!settings.Enabled)
        {
            return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        string cacheKey = CreateCacheKey(request);
        if (cache.TryGetValue(cacheKey, out CacheEntry? cached) && cached.ExpiresAt > now)
        {
            return cached.Links;
        }

        if (now.UtcTicks < Interlocked.Read(ref retryAfterUtcTicks))
        {
            return null;
        }

        try
        {
            IReadOnlyList<StreamingLink> links = [];
            foreach (string title in request.Titles
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                IReadOnlyList<StreamingLink>? match = await FindAsync(request, title, cancellationToken);
                if (match is not null)
                {
                    links = match;
                    break;
                }
            }

            cache[cacheKey] = new CacheEntry(links, now + settings.CacheLifetime);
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
            Interlocked.Exchange(ref retryAfterUtcTicks, (now + settings.FailureBackoff).UtcTicks);
            logger.LogWarning(
                "JustWatch links are unavailable ({ErrorType}); keeping stored links.",
                exception.GetType().Name);
            return null;
        }
    }

    private async Task<IReadOnlyList<StreamingLink>?> FindAsync(
        StreamingLinkRequest request,
        string title,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            query = Query,
            variables = new
            {
                country = request.Region,
                filter = new { searchQuery = title, objectTypes = new[] { "MOVIE" } }
            }
        };

        HttpClient client = httpClientFactory.CreateClient(HttpClientName);
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            options.Value.GraphQlUrl,
            body,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using JsonDocument document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken);

        string expectedTmdbId = request.TmdbId.ToString(CultureInfo.InvariantCulture);
        foreach (JsonElement edge in document.RootElement
            .GetProperty("data")
            .GetProperty("popularTitles")
            .GetProperty("edges")
            .EnumerateArray())
        {
            JsonElement node = edge.GetProperty("node");
            string? tmdbId = GetString(
                node.GetProperty("content").GetProperty("externalIds"),
                "tmdbId");
            if (string.Equals(tmdbId, expectedTmdbId, StringComparison.Ordinal))
            {
                return ToLinks(node.GetProperty("offers"), request.OwnedProviderIds);
            }
        }

        return null;
    }

    internal static IReadOnlyList<StreamingLink> ToLinks(
        JsonElement offers,
        IReadOnlyList<int> ownedProviderIds)
    {
        Dictionary<int, StreamingLink> links = [];
        foreach (JsonElement offer in offers.EnumerateArray())
        {
            JsonElement package = offer.GetProperty("package");
            int providerId = package.GetProperty("packageId").GetInt32();
            string? webUrl = HttpsOrNull(GetString(offer, "standardWebURL"));
            if (GetString(offer, "monetizationType") != "FLATRATE"
                || webUrl is null
                || links.ContainsKey(providerId)
                || !ownedProviderIds.Contains(providerId))
            {
                continue;
            }

            string? tvUrl = GetString(offer, "androidTvUrl");
            links.Add(providerId, new StreamingLink(
                providerId,
                GetString(package, "clearName") ?? string.Empty,
                webUrl,
                HttpsOrNull(GetString(offer, "androidUrl")),
                tvUrl is not null && tvUrl.StartsWith("intent://", StringComparison.Ordinal)
                    ? tvUrl
                    : HttpsOrNull(tvUrl)));
        }

        return ownedProviderIds
            .Where(links.ContainsKey)
            .Select(providerId => links[providerId])
            .ToArray();
    }

    private static string? GetString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    private static string? HttpsOrNull(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            ? value
            : null;
    }

    private static string CreateCacheKey(StreamingLinkRequest request)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{request.Region}:{request.TmdbId}:{string.Join(',', request.OwnedProviderIds)}");
    }

    private sealed record CacheEntry(IReadOnlyList<StreamingLink> Links, DateTimeOffset ExpiresAt);
}
