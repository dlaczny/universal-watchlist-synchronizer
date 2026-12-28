using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads keywords and the film series of one movie from TMDB.</summary>
public sealed partial class TmdbMovieThemesClient(
    HttpClient httpClient,
    IOptions<TmdbOptions> options,
    IOptions<JustWatchOptions> searchOptions,
    ILogger<TmdbMovieThemesClient> logger) : IMovieThemesClient
{
    public async Task<MovieThemes?> GetAsync(int tmdbId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.AccessToken))
        {
            return null;
        }

        try
        {
            using HttpRequestMessage request = new(
                HttpMethod.Get,
                $"{options.Value.BaseUrl.TrimEnd('/')}/movie/{tmdbId}?append_to_response=keywords"
                    + $"&language={Uri.EscapeDataString(searchOptions.Value.Language)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.AccessToken);
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new MovieThemes(tmdbId, [], null, null, null, default);
            }

            response.EnsureSuccessStatusCode();
            MovieResponse? movie = await response.Content.ReadFromJsonAsync<MovieResponse>(cancellationToken);
            return new MovieThemes(
                tmdbId,
                movie?.Keywords?.Keywords?.Select(keyword => keyword.Name).ToArray() ?? [],
                movie?.Saga?.Id,
                movie?.Saga is null ? null : SagaWord().Replace(movie.Saga.Name, string.Empty).Trim(),
                DateOnly.TryParse(movie?.ReleaseDate, CultureInfo.InvariantCulture, out DateOnly released)
                    ? released
                    : null,
                default);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException)
        {
            logger.LogWarning("TMDB themes are unavailable ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // TMDB names a series "Alien Collection" or "Obcy - Kolekcja".
    [GeneratedRegex(@"\s*[-\u2013\u2014:(\[]?\s*\b(kolekcja|collection)\b\s*[)\]]?\s*$|^\s*kolekcja\s*[-\u2013:]?\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SagaWord();

    private sealed record MovieResponse(
        [property: JsonPropertyName("release_date")] string? ReleaseDate,
        [property: JsonPropertyName("belongs_to_collection")] SagaResponse? Saga,
        [property: JsonPropertyName("keywords")] KeywordsResponse? Keywords);

    private sealed record SagaResponse(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("name")] string Name);

    private sealed record KeywordsResponse(
        [property: JsonPropertyName("keywords")] IReadOnlyList<KeywordResponse>? Keywords);

    private sealed record KeywordResponse([property: JsonPropertyName("name")] string Name);
}
