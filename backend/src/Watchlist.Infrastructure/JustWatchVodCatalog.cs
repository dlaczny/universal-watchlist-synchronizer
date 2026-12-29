using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads series, episodes, and movies from JustWatch's unofficial GraphQL API and keeps them for a while.</summary>
public sealed class JustWatchVodCatalog(
    IHttpClientFactory httpClientFactory,
    IOptions<JustWatchOptions> options,
    TmdbEnrichmentSettings settings,
    TimeProvider timeProvider) : IVodCatalog
{
    private const int PageSize = 100;
    private const int MaximumPages = 10;

    private const string TitleContent =
        """
        id
        local: content(country: $country, language: $language) { title originalTitle runtime externalIds { tmdbId } }
        english: content(country: $country, language: "en") { title }
        """;

    private const string Offers = "offers(country: $country, platform: WEB) { standardWebURL }";

    private const string ShowFields =
        $$"""
        {{TitleContent}}
        seasons {
          content(country: $country, language: "en") { seasonNumber }
          episodes {
            local: content(country: $country, language: $language) { episodeNumber title runtime }
            english: content(country: $country, language: "en") { title }
            {{Offers}}
          }
        }
        """;

    private const string FindShowsQuery =
        $$"""
        query FindShows($country: Country!, $language: Language!, $filter: TitleFilter) {
          popularTitles(country: $country, filter: $filter, first: 4) {
            edges { node { ... on Show { {{ShowFields}} } } }
          }
        }
        """;

    private const string FindMoviesQuery =
        $$"""
        query FindMovies($country: Country!, $language: Language!, $filter: TitleFilter, $offset: Int, $first: Int!) {
          popularTitles(country: $country, filter: $filter, first: $first, offset: $offset) {
            edges { node { ... on Movie { {{TitleContent}} {{Offers}} } } }
          }
        }
        """;

    private const string ServiceShowsQuery =
        """
        query ServiceShows($country: Country!, $language: Language!, $filter: TitleFilter, $offset: Int, $first: Int!) {
          popularTitles(country: $country, filter: $filter, first: $first, offset: $offset) {
            edges { node { ... on Show {
              id
              local: content(country: $country, language: $language) { externalIds { tmdbId } }
            } } }
          }
        }
        """;

    private const string ShowQuery =
        $$"""
        query GetShow($country: Country!, $language: Language!, $id: ID!) {
          node(id: $id) { ... on Show { {{ShowFields}} } }
        }
        """;

    private readonly ConcurrentDictionary<string, CacheEntry> cache = new();

    public Task<IReadOnlyList<VodShow>> FindShowsAsync(string title, CancellationToken cancellationToken)
    {
        return ReadAsync(
            FindShowsQuery,
            new { country = settings.ProviderRegion, language = options.Value.Language, filter = Search(title, "SHOW") },
            data => (IReadOnlyList<VodShow>)Nodes(data).Select(ToShow).OfType<VodShow>().ToArray(),
            cancellationToken);
    }

    public Task<IReadOnlyList<VodMovie>> FindMoviesAsync(string title, CancellationToken cancellationToken)
    {
        return ReadMoviesAsync(Search(title, "MOVIE"), 0, 10, cancellationToken);
    }

    public Task<IReadOnlyList<VodShowReference>> GetServiceShowsAsync(
        int providerId,
        CancellationToken cancellationToken)
    {
        return CachedAsync<IReadOnlyList<VodShowReference>>($"shows:{providerId}", async () =>
        {
            List<VodShowReference> shows = [];
            for (int page = 0; page < MaximumPages; page++)
            {
                JsonElement[] nodes = await ReadAsync(
                    ServiceShowsQuery,
                    Page(Service(providerId, "SHOW"), page * PageSize, PageSize),
                    // The document is disposed after this call.
                    data => Nodes(data).Select(node => node.Clone()).ToArray(),
                    cancellationToken);
                shows.AddRange(nodes
                    .Where(node => TmdbId(node) is not null)
                    .Select(node => new VodShowReference(node.GetProperty("id").GetString()!, TmdbId(node)!.Value)));
                if (nodes.Length < PageSize)
                {
                    break;
                }
            }

            return shows;
        });
    }

    public Task<VodShow?> GetShowAsync(string id, CancellationToken cancellationToken)
    {
        return CachedAsync($"show:{id}", () => ReadAsync(
            ShowQuery,
            new { country = settings.ProviderRegion, language = options.Value.Language, id },
            data => data.GetProperty("node") is { ValueKind: JsonValueKind.Object } show ? ToShow(show) : null,
            cancellationToken));
    }

    public async IAsyncEnumerable<VodMovie> GetServiceMoviesAsync(
        int providerId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // JustWatch does not go further than about two thousand titles.
        for (int offset = 0; offset < 2 * MaximumPages * PageSize; offset += PageSize)
        {
            int start = offset;
            IReadOnlyList<VodMovie> movies = await CachedAsync(
                $"movies:{providerId}:{start}",
                () => ReadMoviesAsync(Service(providerId, "MOVIE"), start, PageSize, cancellationToken));
            foreach (VodMovie movie in movies)
            {
                yield return movie;
            }

            if (movies.Count == 0)
            {
                yield break;
            }
        }
    }

    private Task<IReadOnlyList<VodMovie>> ReadMoviesAsync(
        object filter,
        int offset,
        int first,
        CancellationToken cancellationToken)
    {
        return ReadAsync(
            FindMoviesQuery,
            Page(filter, offset, first),
            data => (IReadOnlyList<VodMovie>)Nodes(data)
                .Where(node => TmdbId(node) is not null && Titles(node).Length > 0)
                .Select(node => new VodMovie(TmdbId(node)!.Value, Titles(node), Runtime(node), Links(node)))
                .ToArray(),
            cancellationToken);
    }

    private object Page(object filter, int offset, int first)
    {
        return new { country = settings.ProviderRegion, language = options.Value.Language, filter, offset, first };
    }

    private static object Search(string title, string type)
    {
        return new { searchQuery = title, objectTypes = new[] { type } };
    }

    private static object Service(int providerId, string type)
    {
        string code = StreamingServices.Find(providerId)?.JustWatchCode
            ?? throw new ArgumentOutOfRangeException(nameof(providerId));
        return new { packages = new[] { code }, objectTypes = new[] { type } };
    }

    private async Task<T> CachedAsync<T>(string key, Func<Task<T>> read)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (cache.TryGetValue(key, out CacheEntry? cached) && cached.ExpiresAt > now)
        {
            return (T)cached.Value!;
        }

        T value = await read();
        cache[key] = new CacheEntry(value, now + options.Value.CacheLifetime);
        return value;
    }

    private async Task<T> ReadAsync<T>(
        string query,
        object variables,
        Func<JsonElement, T> convert,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            throw new VodCatalogUnavailableException("JustWatch is turned off.");
        }

        try
        {
            using HttpResponseMessage response = await httpClientFactory
                .CreateClient(JustWatchStreamingLinkClient.HttpClientName)
                .PostAsJsonAsync(options.Value.GraphQlUrl, new { query, variables }, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return convert(document.RootElement.GetProperty("data"));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException
                or OperationCanceledException
                or JsonException
                or InvalidOperationException
                or KeyNotFoundException)
        {
            throw new VodCatalogUnavailableException("JustWatch cannot be read.", exception);
        }
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement data)
    {
        return data.GetProperty("popularTitles").GetProperty("edges").EnumerateArray()
            .Select(edge => edge.GetProperty("node"));
    }

    private static VodShow? ToShow(JsonElement show)
    {
        string[] titles = Titles(show);
        return TmdbId(show) is not int tmdbId || titles.Length == 0
            ? null
            : new VodShow(
                tmdbId,
                titles,
                show.GetProperty("seasons").EnumerateArray()
                    .Where(season => Number(season.GetProperty("content"), "seasonNumber") is > 0)
                    .SelectMany(season => season.GetProperty("episodes").EnumerateArray()
                        .Where(episode => Number(episode.GetProperty("local"), "episodeNumber") is > 0)
                        .Select(episode => new VodEpisode(
                            Number(season.GetProperty("content"), "seasonNumber")!.Value,
                            Number(episode.GetProperty("local"), "episodeNumber")!.Value,
                            Titles(episode),
                            Runtime(episode),
                            Links(episode))))
                    .ToArray());
    }

    /// <summary>The local title comes first.</summary>
    private static string[] Titles(JsonElement node)
    {
        JsonElement local = node.GetProperty("local");
        return new[] { Text(local, "title"), Text(node.GetProperty("english"), "title"), Text(local, "originalTitle") }
            .OfType<string>()
            .Where(title => title.Length > 0)
            .Distinct()
            .ToArray();
    }

    private static int? Runtime(JsonElement node)
    {
        return Number(node.GetProperty("local"), "runtime") is int minutes and > 0 ? minutes : null;
    }

    private static string[] Links(JsonElement node)
    {
        return node.GetProperty("offers").EnumerateArray()
            .Select(offer => Text(offer, "standardWebURL"))
            .OfType<string>()
            .Distinct()
            .ToArray();
    }

    private static int? TmdbId(JsonElement node)
    {
        return node.GetProperty("local").TryGetProperty("externalIds", out JsonElement ids)
            && ids.ValueKind == JsonValueKind.Object
            && int.TryParse(Text(ids, "tmdbId"), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                ? id
                : null;
    }

    private static string? Text(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? Number(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;
    }

    private sealed record CacheEntry(object? Value, DateTimeOffset ExpiresAt);
}
