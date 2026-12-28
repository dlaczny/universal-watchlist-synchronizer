using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

/// <summary>
/// Reads IMDb, Rotten Tomatoes, Metacritic, and Letterboxd ratings from the MDBList batch endpoint.
/// </summary>
public sealed class MdbListRatingsSource(
    IHttpClientFactory httpClientFactory,
    IOptions<MdbListOptions> options,
    ILogger<MdbListRatingsSource> logger) : IMovieRatingsSource
{
    public const string HttpClientName = "mdblist";

    public string Name => "mdblist";

    public bool IsEnabled => !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    public int BatchSize => 200;

    public async Task<IReadOnlyDictionary<int, MovieRatings>?> GetAsync(
        IReadOnlyList<MovieRatingsRequest> movies,
        CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = new(
                HttpMethod.Post,
                // MDBList reads API keys only from the query. HttpClient logs leave the query out.
                $"{options.Value.BaseUrl.TrimEnd('/')}/tmdb/movie/?apikey={Uri.EscapeDataString(options.Value.ApiKey)}");
            request.Content = JsonContent.Create(new { ids = movies.Select(movie => movie.TmdbId).ToArray() });
            using HttpResponseMessage response = await httpClientFactory
                .CreateClient(HttpClientName)
                .SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using JsonDocument document = await JsonDocument.ParseAsync(
                stream,
                cancellationToken: cancellationToken);

            Dictionary<int, MovieRatings> ratings = [];
            foreach (JsonElement movie in document.RootElement.EnumerateArray())
            {
                if (GetTmdbId(movie) is int tmdbId
                    && movie.TryGetProperty("ratings", out JsonElement values)
                    && values.ValueKind == JsonValueKind.Array)
                {
                    ratings[tmdbId] = ToRatings(values);
                }
            }

            return ratings;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException)
        {
            logger.LogWarning(
                "MDBList ratings are unavailable ({ErrorType}, {StatusCode}).",
                exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode);
            return null;
        }
    }

    private static int? GetTmdbId(JsonElement movie)
    {
        if (movie.TryGetProperty("ids", out JsonElement ids)
            && ids.ValueKind == JsonValueKind.Object
            && GetNumber(ids, "tmdb") is double nested)
        {
            return (int)nested;
        }

        return (int?)(GetNumber(movie, "tmdbid") ?? GetNumber(movie, "id"));
    }

    private static MovieRatings ToRatings(JsonElement values)
    {
        Dictionary<string, double> bySource = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement value in values.EnumerateArray())
        {
            if (value.TryGetProperty("source", out JsonElement source)
                && source.ValueKind == JsonValueKind.String
                && GetNumber(value, "value") is double number and > 0)
            {
                bySource[source.GetString()!] = number;
            }
        }

        return new MovieRatings(
            Get("imdb"),
            Round(Get("tomatoes")),
            Round(Get("metacritic")),
            // MDBList doubles Letterboxd's scale of 0 to 5.
            Get("letterboxd") / 2);

        double? Get(string source) => bySource.TryGetValue(source, out double number) ? number : null;
    }

    private static int? Round(double? value)
    {
        return value is null ? null : (int)Math.Round(value.Value, MidpointRounding.AwayFromZero);
    }

    private static double? GetNumber(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
    }
}
