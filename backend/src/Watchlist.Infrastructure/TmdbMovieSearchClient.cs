using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

/// <summary>Finds movies by localized or original title through TMDB.</summary>
public sealed class TmdbMovieSearchClient(
    HttpClient httpClient,
    IOptions<TmdbOptions> options,
    IOptions<JustWatchOptions> searchOptions,
    ILogger<TmdbMovieSearchClient> logger) : IMovieSearchClient
{
    private const string ImageBaseUrl = "https://image.tmdb.org/t/p";

    // TMDB's fixed movie genre IDs, with the names that enriched movies use.
    private static readonly Dictionary<int, string> GenreNames = new()
    {
        [28] = "Action",
        [12] = "Adventure",
        [16] = "Animation",
        [35] = "Comedy",
        [80] = "Crime",
        [99] = "Documentary",
        [18] = "Drama",
        [10751] = "Family",
        [14] = "Fantasy",
        [36] = "History",
        [27] = "Horror",
        [10402] = "Music",
        [9648] = "Mystery",
        [10749] = "Romance",
        [878] = "Science Fiction",
        [10770] = "TV Movie",
        [53] = "Thriller",
        [10752] = "War",
        [37] = "Western"
    };

    public async Task<IReadOnlyList<StreamingCatalogMovie>?> SearchAsync(
        string query,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.AccessToken))
        {
            return null;
        }

        try
        {
            using HttpRequestMessage request = new(
                HttpMethod.Get,
                $"{options.Value.BaseUrl.TrimEnd('/')}/search/movie?include_adult=false"
                    + $"&language={Uri.EscapeDataString(searchOptions.Value.Language)}"
                    + $"&query={Uri.EscapeDataString(query)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.AccessToken);
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            SearchResponse? found = await response.Content.ReadFromJsonAsync<SearchResponse>(cancellationToken);
            return found?.Results?.Select(ToMovie).ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException)
        {
            logger.LogWarning("TMDB search is unavailable ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private static StreamingCatalogMovie ToMovie(SearchResult movie)
    {
        return new StreamingCatalogMovie(
            movie.Id,
            movie.Title,
            movie.OriginalTitle,
            DateOnly.TryParse(movie.ReleaseDate, CultureInfo.InvariantCulture, out DateOnly released)
                ? released.Year
                : null,
            string.IsNullOrWhiteSpace(movie.Overview) ? null : movie.Overview,
            movie.PosterPath is null ? null : $"{ImageBaseUrl}/w500{movie.PosterPath}",
            movie.BackdropPath is null ? null : $"{ImageBaseUrl}/w1280{movie.BackdropPath}",
            null,
            (movie.GenreIds ?? [])
                .Where(GenreNames.ContainsKey)
                .Select(id => GenreNames[id])
                .ToArray(),
            MovieRatings.None,
            []);
    }

    private sealed record SearchResponse(
        [property: JsonPropertyName("results")] IReadOnlyList<SearchResult>? Results);

    private sealed record SearchResult(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("original_title")] string? OriginalTitle,
        [property: JsonPropertyName("release_date")] string? ReleaseDate,
        [property: JsonPropertyName("overview")] string? Overview,
        [property: JsonPropertyName("poster_path")] string? PosterPath,
        [property: JsonPropertyName("backdrop_path")] string? BackdropPath,
        [property: JsonPropertyName("genre_ids")] IReadOnlyList<int>? GenreIds);
}
