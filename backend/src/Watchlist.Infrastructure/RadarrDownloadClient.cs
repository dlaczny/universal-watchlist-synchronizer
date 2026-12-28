using System.Globalization;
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
    private bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.BaseUrl) && !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    public async Task<MovieDownloadResult> RequestAsync(int tmdbId, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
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
        catch (Exception exception) when (IsExpected(exception))
        {
            LogFailure(exception);
            return MovieDownloadResult.Unavailable;
        }
    }

    public async Task<DownloadStatus> GetStatusAsync(int tmdbId, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return new DownloadStatus(DownloadStates.NotConfigured);
        }

        try
        {
            JsonNode? movie = (await SendAsync(
                HttpMethod.Get,
                $"movie?tmdbId={tmdbId}",
                null,
                cancellationToken))?.AsArray().FirstOrDefault();
            if (movie is null)
            {
                return new DownloadStatus(DownloadStates.None);
            }

            if (movie["hasFile"]?.GetValue<bool>() == true)
            {
                return new DownloadStatus(DownloadStates.Downloaded);
            }

            int id = movie["id"]!.GetValue<int>();
            JsonNode? download = (await SendAsync(
                HttpMethod.Get,
                $"queue/details?movieId={id}",
                null,
                cancellationToken))?.AsArray().FirstOrDefault();
            if (download is not null)
            {
                return ToStatus(download);
            }

            if (movie["monitored"]?.GetValue<bool>() != true)
            {
                return new DownloadStatus(DownloadStates.None);
            }

            JsonArray? commands = (await SendAsync(HttpMethod.Get, "command", null, cancellationToken))?.AsArray();
            bool searching = commands?.Any(command =>
                command?["name"]?.GetValue<string>() == "MoviesSearch"
                && command["status"]?.GetValue<string>() is "queued" or "started"
                && command["body"]?["movieIds"]?.AsArray().Any(movieId => movieId?.GetValue<int>() == id) == true)
                == true;
            return new DownloadStatus(searching ? DownloadStates.Searching : DownloadStates.Waiting);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            LogFailure(exception);
            return new DownloadStatus(DownloadStates.Unavailable);
        }
    }

    internal static DownloadStatus ToStatus(JsonNode download)
    {
        double size = download["size"]?.GetValue<double>() ?? 0;
        double left = download["sizeleft"]?.GetValue<double>() ?? 0;
        bool stalled = download["trackedDownloadStatus"]?.GetValue<string>() is "warning" or "error"
            || download["status"]?.GetValue<string>() is "warning" or "failed";
        if (size > 0 && left <= 0)
        {
            return new DownloadStatus(DownloadStates.Importing, Stalled: stalled);
        }

        int? minutes = TimeSpan.TryParse(
            download["timeleft"]?.GetValue<string>(),
            CultureInfo.InvariantCulture,
            out TimeSpan time)
                ? (int)Math.Ceiling(time.TotalMinutes)
                : null;
        return new DownloadStatus(
            DownloadStates.Downloading,
            size > 0 ? (int)Math.Clamp(100 * (size - left) / size, 0, 100) : 0,
            minutes,
            stalled);
    }

    public async Task RefreshListsAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return;
        }

        try
        {
            await SendAsync(
                HttpMethod.Post,
                "command",
                new JsonObject { ["name"] = "ImportListSync" },
                cancellationToken);
        }
        catch (Exception exception) when (
            IsExpected(exception) && !cancellationToken.IsCancellationRequested)
        {
            LogFailure(exception);
        }
    }

    private static bool IsExpected(Exception exception)
    {
        return exception is HttpRequestException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException
            or NullReferenceException;
    }

    private void LogFailure(Exception exception)
    {
        logger.LogWarning(
            "Radarr request failed ({ErrorType}, {StatusCode}).",
            exception.GetType().Name,
            (exception as HttpRequestException)?.StatusCode);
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
