using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>
/// Requests single movies in Radarr. New movies get the quality profile and folder of the first
/// import list, so they are treated like the watchlist movies.
/// </summary>
public sealed class RadarrDownloadClient(
    HttpClient httpClient,
    IOptions<RadarrOptions> options,
    ILogger<RadarrDownloadClient> logger) : IMovieDownloadClient
{
    public async Task<MovieDownloadResult> RequestAsync(int tmdbId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.BaseUrl) || string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            return MovieDownloadResult.NotConfigured;
        }

        try
        {
            JsonNode? existing = (await SendAsync(
                HttpMethod.Get,
                $"movie?tmdbId={tmdbId}",
                null,
                cancellationToken))?.AsArray().FirstOrDefault();
            if (existing is not null)
            {
                return await SearchAgainAsync(existing.AsObject(), cancellationToken);
            }

            JsonNode settings = await GetAddSettingsAsync(cancellationToken);
            await SendAsync(
                HttpMethod.Post,
                "movie",
                new JsonObject
                {
                    ["tmdbId"] = tmdbId,
                    ["title"] = $"tmdb-{tmdbId}",
                    ["qualityProfileId"] = settings["qualityProfileId"]!.GetValue<int>(),
                    ["rootFolderPath"] = settings["rootFolderPath"]!.GetValue<string>(),
                    ["minimumAvailability"] = settings["minimumAvailability"]!.GetValue<string>(),
                    ["monitored"] = true,
                    ["addOptions"] = new JsonObject
                    {
                        ["monitor"] = "movieOnly",
                        ["searchForMovie"] = true
                    }
                },
                cancellationToken);
            return MovieDownloadResult.Added;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException
            or NullReferenceException)
        {
            logger.LogWarning(
                "Radarr request failed ({ErrorType}, {StatusCode}).",
                exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode);
            return MovieDownloadResult.Unavailable;
        }
    }

    private async Task<MovieDownloadResult> SearchAgainAsync(
        JsonObject movie,
        CancellationToken cancellationToken)
    {
        if (movie["hasFile"]?.GetValue<bool>() == true)
        {
            return MovieDownloadResult.AlreadyDownloaded;
        }

        int id = movie["id"]!.GetValue<int>();
        if (movie["monitored"]?.GetValue<bool>() != true)
        {
            movie["monitored"] = true;
            await SendAsync(HttpMethod.Put, $"movie/{id}", movie, cancellationToken);
        }

        await SendAsync(
            HttpMethod.Post,
            "command",
            new JsonObject { ["name"] = "MoviesSearch", ["movieIds"] = new JsonArray(id) },
            cancellationToken);
        return MovieDownloadResult.SearchStarted;
    }

    private async Task<JsonNode> GetAddSettingsAsync(CancellationToken cancellationToken)
    {
        JsonNode? list = (await SendAsync(HttpMethod.Get, "importlist", null, cancellationToken))
            ?.AsArray()
            .FirstOrDefault();
        return list ?? throw new InvalidOperationException("Radarr has no import list to copy settings from.");
    }

    private async Task<JsonNode?> SendAsync(
        HttpMethod method,
        string path,
        JsonNode? body,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, $"{options.Value.BaseUrl.TrimEnd('/')}/api/v3/{path}");
        request.Headers.Add("X-Api-Key", options.Value.ApiKey);
        request.Content = body is null ? null : JsonContent.Create(body);
        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        string content = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(content) ? null : JsonNode.Parse(content);
    }
}
