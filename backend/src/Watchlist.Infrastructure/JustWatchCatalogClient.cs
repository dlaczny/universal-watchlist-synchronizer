using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

/// <summary>
/// Searches streaming catalogs and reads ratings through JustWatch's unofficial GraphQL API.
/// Every failure is reported as "unavailable" and never fails a sync.
/// </summary>
public sealed class JustWatchCatalogClient(
    IHttpClientFactory httpClientFactory,
    IOptions<JustWatchOptions> options,
    TmdbEnrichmentSettings settings,
    TimeProvider timeProvider,
    ILogger<JustWatchCatalogClient> logger) : IStreamingCatalogClient, IMovieRatingsSource, IPopularTitlesClient
{
    private const string ImageBaseUrl = "https://images.justwatch.com";

    private const string TitleFields =
        """
        content(country: $country, language: $language) {
          title
          originalTitle
          originalReleaseYear
          shortDescription
          runtime
          posterUrl(profile: S332, format: JPG)
          backdrops(profile: S1440, format: JPG) { backdropUrl }
          genres { shortName }
          externalIds { tmdbId }
          scoring { imdbScore tomatoMeter }
        }
        english: content(country: $country, language: "en") { title }
        offers(country: $country, platform: WEB) {
          monetizationType
          package { packageId clearName }
          standardWebURL
          androidUrl: deeplinkURL(platform: ANDROID)
          androidTvUrl: deeplinkURL(platform: ANDROID_TV)
        }
        """;

    private const string SearchQuery =
        $$"""
        query SearchMovies($country: Country!, $language: Language!, $owned: TitleFilter, $any: TitleFilter) {
          owned: popularTitles(country: $country, filter: $owned, first: 40) { edges { node { ...movie } } }
          any: popularTitles(country: $country, filter: $any, first: 10) { edges { node { ...movie } } }
        }
        fragment movie on Movie {
          {{TitleFields}}
        }
        """;

    // Watched titles leave gaps, so this reads more titles than are shown.
    private const string ChartQuery =
        $$"""
        query Chart($country: Country!, $language: Language!, $filter: StreamingChartsFilter) {
          popular: streamingCharts(country: $country, filter: $filter, first: 100) {
            edges {
              node {
                ... on Movie { {{TitleFields}} }
                ... on Show { {{TitleFields}} }
              }
            }
          }
        }
        """;

    /// <summary>Without a country the chart is that of the whole world.</summary>
    private static readonly string WorldChartQuery = ChartQuery.Replace(
        "streamingCharts(country: $country, ",
        "streamingCharts(",
        StringComparison.Ordinal);

    // JustWatch codes to the genre names that TMDB uses.
    private static readonly Dictionary<string, string> GenreNames = new(StringComparer.Ordinal)
    {
        ["act"] = "Action",
        ["ani"] = "Animation",
        ["cmy"] = "Comedy",
        ["crm"] = "Crime",
        ["doc"] = "Documentary",
        ["drm"] = "Drama",
        ["fml"] = "Family",
        ["fnt"] = "Fantasy",
        ["hrr"] = "Horror",
        ["hst"] = "History",
        ["msc"] = "Music",
        ["rma"] = "Romance",
        ["scf"] = "Science Fiction",
        ["trl"] = "Thriller",
        ["war"] = "War",
        ["wsn"] = "Western"
    };

    private readonly ConcurrentDictionary<string, PopularEntry> popular = new();

    public string Name => "justwatch";

    public bool IsEnabled => options.Value.Enabled;

    public int BatchSize => 20;

    public async Task<IReadOnlyList<StreamingCatalogMovie>?> SearchAsync(
        string query,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        string[] packages = providerIds
            .Select(StreamingServices.Find)
            .Where(service => service is not null)
            .Select(service => service!.JustWatchCode)
            .ToArray();
        string[] movieType = ["MOVIE"];
        using JsonDocument? document = await PostAsync(
            SearchQuery,
            new
            {
                country = region,
                language = options.Value.Language,
                // With no chosen service, nothing gets links and only known movies remain.
                owned = packages.Length == 0
                    ? (object)new { searchQuery = query, objectTypes = movieType }
                    : new { searchQuery = query, objectTypes = movieType, packages },
                any = new { searchQuery = query, objectTypes = movieType }
            },
            cancellationToken);
        if (document is null)
        {
            return null;
        }

        try
        {
            JsonElement data = document.RootElement.GetProperty("data");
            return Nodes(data, "owned")
                .Concat(Nodes(data, "any"))
                .Select(node => ToMovie(node, providerIds))
                .Where(movie => movie is not null)
                .Select(movie => movie!)
                .ToArray();
        }
        catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException)
        {
            return Unavailable<IReadOnlyList<StreamingCatalogMovie>>(exception);
        }
    }

    async Task<IReadOnlyList<PopularTitle>?> IPopularTitlesClient.GetAsync(
        bool series,
        bool world,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        string key = $"{series}:{world}:{region}:{string.Join(',', providerIds)}";
        if (popular.TryGetValue(key, out PopularEntry? cached) && cached.ExpiresAt > now)
        {
            return cached.Titles;
        }

        IReadOnlyList<PopularTitle>? titles = await ReadPopularAsync(
            series,
            world,
            region,
            providerIds,
            cancellationToken);
        // After a failure the last known titles stay for a while.
        popular[key] = titles is null
            ? new PopularEntry(cached?.Titles, now + options.Value.FailureBackoff)
            : new PopularEntry(titles, now + options.Value.PopularLifetime);
        return popular[key].Titles;
    }

    private async Task<IReadOnlyList<PopularTitle>?> ReadPopularAsync(
        bool series,
        bool world,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken)
    {
        using JsonDocument? document = await PostAsync(
            world ? WorldChartQuery : ChartQuery,
            new
            {
                country = region,
                language = options.Value.Language,
                filter = new
                {
                    objectType = series ? "SHOW" : "MOVIE",
                    category = "WEEKLY_POPULARITY_SAME_CONTENT_TYPE"
                }
            },
            cancellationToken);
        if (document is null)
        {
            return null;
        }

        try
        {
            return Nodes(document.RootElement.GetProperty("data"), "popular")
                .Select(node => (Title: ToMovie(node, providerIds), Offers: ToOffers(node.GetProperty("offers"))))
                .Where(entry => entry.Title is not null)
                .Select(entry => new PopularTitle(entry.Title!, entry.Offers))
                .ToArray();
        }
        catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException)
        {
            return Unavailable<IReadOnlyList<PopularTitle>>(exception);
        }
    }

    private static MarketOffers ToOffers(JsonElement offers)
    {
        ILookup<string?, string> names = offers.EnumerateArray()
            .ToLookup(
                offer => GetString(offer, "monetizationType"),
                offer =>
                {
                    JsonElement package = offer.GetProperty("package");
                    return StreamingServices.Find(package.GetProperty("packageId").GetInt32())?.Name
                        ?? GetString(package, "clearName")
                        ?? string.Empty;
                });
        string[] subscription = Names("FLATRATE", "FLATRATE_AND_BUY");
        // The same service sold inside Prime Video says nothing new.
        string[] direct = subscription
            .Where(name => !name.EndsWith(" Amazon Channel", StringComparison.Ordinal))
            .ToArray();
        return new MarketOffers(
            direct.Length > 0 ? direct : subscription,
            Names("FREE", "ADS"),
            Names("RENT", "BUY"));

        string[] Names(params string[] types)
        {
            return types.SelectMany(type => names[type]).Where(name => name.Length > 0).Distinct().ToArray();
        }
    }

    public async Task<IReadOnlyDictionary<int, MovieRatings>?> GetAsync(
        IReadOnlyList<MovieRatingsRequest> movies,
        CancellationToken cancellationToken)
    {
        StringBuilder query = new("query MovieRatings($country: Country!");
        Dictionary<string, object> variables = new() { ["country"] = settings.ProviderRegion };
        for (int index = 0; index < movies.Count; index++)
        {
            MovieRatingsRequest movie = movies[index];
            query.Append(CultureInfo.InvariantCulture, $", $f{index}: TitleFilter");
            Dictionary<string, object> filter = new()
            {
                ["searchQuery"] = movie.Title,
                ["objectTypes"] = new[] { "MOVIE" }
            };
            if (movie.Year is int year)
            {
                filter["releaseYear"] = new { min = year - 1, max = year + 1 };
            }

            variables[string.Create(CultureInfo.InvariantCulture, $"f{index}")] = filter;
        }

        query.Append(") {");
        for (int index = 0; index < movies.Count; index++)
        {
            query.Append(CultureInfo.InvariantCulture, $" m{index}: popularTitles(country: $country, filter: $f{index}, first: 8)")
                .Append(" { edges { node { ... on Movie { content(country: $country, language: \"en\")")
                .Append(" { externalIds { tmdbId } scoring { imdbScore tomatoMeter } } } } } }");
        }

        query.Append(" }");
        using JsonDocument? document = await PostAsync(query.ToString(), variables, cancellationToken);
        if (document is null)
        {
            return null;
        }

        try
        {
            JsonElement data = document.RootElement.GetProperty("data");
            Dictionary<int, MovieRatings> ratings = [];
            for (int index = 0; index < movies.Count; index++)
            {
                foreach (JsonElement node in Nodes(data, string.Create(CultureInfo.InvariantCulture, $"m{index}")))
                {
                    JsonElement content = node.GetProperty("content");
                    if (GetTmdbId(content) == movies[index].TmdbId)
                    {
                        ratings[movies[index].TmdbId] = ToRatings(content);
                        break;
                    }
                }
            }

            return ratings;
        }
        catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException)
        {
            return Unavailable<IReadOnlyDictionary<int, MovieRatings>>(exception);
        }
    }

    private async Task<JsonDocument?> PostAsync(
        string query,
        object variables,
        CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClientFactory
                .CreateClient(JustWatchStreamingLinkClient.HttpClientName)
                .PostAsJsonAsync(options.Value.GraphQlUrl, new { query, variables }, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException)
        {
            return Unavailable<JsonDocument>(exception);
        }
    }

    private T? Unavailable<T>(Exception exception)
        where T : class
    {
        logger.LogWarning("JustWatch catalog is unavailable ({ErrorType}).", exception.GetType().Name);
        return null;
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement data, string alias)
    {
        return data.GetProperty(alias)
            .GetProperty("edges")
            .EnumerateArray()
            .Select(edge => edge.GetProperty("node"))
            .Where(node => node.TryGetProperty("content", out _));
    }

    private static StreamingCatalogMovie? ToMovie(JsonElement node, IReadOnlyList<int> providerIds)
    {
        JsonElement content = node.GetProperty("content");
        string? title = GetString(content, "title");
        if (GetTmdbId(content) is not int tmdbId || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        return new StreamingCatalogMovie(
            tmdbId,
            GetEnglishTitle(node) ?? title,
            GetString(content, "originalTitle"),
            (int?)GetNumber(content, "originalReleaseYear"),
            GetString(content, "shortDescription"),
            ToImageUrl(GetString(content, "posterUrl")),
            content.GetProperty("backdrops").EnumerateArray()
                .Select(backdrop => ToImageUrl(GetString(backdrop, "backdropUrl")))
                .FirstOrDefault(),
            (int?)GetNumber(content, "runtime"),
            content.GetProperty("genres").EnumerateArray()
                .Select(genre => GetString(genre, "shortName"))
                .Where(code => code is not null && GenreNames.ContainsKey(code))
                .Select(code => GenreNames[code!])
                .ToArray(),
            ToRatings(content),
            JustWatchStreamingLinkClient.ToLinks(node.GetProperty("offers"), providerIds)
                .Select(link => link with
                {
                    ProviderName = StreamingServices.Find(link.ProviderId)?.Name ?? link.ProviderName
                })
                .ToArray())
        {
            LocalizedTitle = title
        };
    }

    private static string? GetEnglishTitle(JsonElement node)
    {
        string? title = node.TryGetProperty("english", out JsonElement english)
            && english.ValueKind == JsonValueKind.Object
                ? GetString(english, "title")
                : null;
        return string.IsNullOrWhiteSpace(title) ? null : title;
    }

    private static MovieRatings ToRatings(JsonElement content)
    {
        return content.TryGetProperty("scoring", out JsonElement scoring)
            && scoring.ValueKind == JsonValueKind.Object
                ? new MovieRatings(
                    GetNumber(scoring, "imdbScore"),
                    (int?)GetNumber(scoring, "tomatoMeter"),
                    null,
                    null)
                : MovieRatings.None;
    }

    private static int? GetTmdbId(JsonElement content)
    {
        return content.TryGetProperty("externalIds", out JsonElement ids)
            && ids.ValueKind == JsonValueKind.Object
            && int.TryParse(GetString(ids, "tmdbId"), CultureInfo.InvariantCulture, out int tmdbId)
                ? tmdbId
                : null;
    }

    private static string? ToImageUrl(string? path)
    {
        return path is not null && path.StartsWith('/') ? ImageBaseUrl + path : null;
    }

    private static string? GetString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static double? GetNumber(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
    }

    private sealed record PopularEntry(IReadOnlyList<PopularTitle>? Titles, DateTimeOffset ExpiresAt);
}
