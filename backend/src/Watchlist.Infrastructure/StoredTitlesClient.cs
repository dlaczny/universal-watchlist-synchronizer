using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads and deletes the files that Radarr and Sonarr manage.</summary>
public sealed class StoredTitlesClient(
    HttpClient httpClient,
    IOptions<RadarrOptions> radarr,
    IOptions<SonarrOptions> sonarr,
    ILogger<StoredTitlesClient> logger) : IStoredTitlesClient
{
    /// <summary>Different releases that must be available to download a title again.</summary>
    public const int MinimumReleases = 2;

    public const int MinimumSeeders = 10;

    public async Task<StoredTitles?> GetAsync(CancellationToken cancellationToken)
    {
        StoredTitles? stored = null;
        await RunAsync(
            async () =>
            {
                JsonArray movies = (await SendAsync(true, HttpMethod.Get, "movie", null, cancellationToken))!.AsArray();
                JsonArray series = (await SendAsync(false, HttpMethod.Get, "series", null, cancellationToken))!.AsArray();
                JsonArray disks = (await SendAsync(true, HttpMethod.Get, "diskspace", null, cancellationToken))!.AsArray();
                string folder = movies[0]!["path"]!.GetValue<string>();
                JsonNode disk = disks
                    .Where(candidate => IsInside(folder, candidate!["path"]!.GetValue<string>()))
                    .MaxBy(candidate => candidate!["path"]!.GetValue<string>().Length)!;
                stored = new StoredTitles(
                    disk["totalSpace"]!.GetValue<long>(),
                    disk["freeSpace"]!.GetValue<long>(),
                    [
                        .. movies
                            .Where(movie => movie!["hasFile"]?.GetValue<bool>() == true && Id(movie, "tmdbId") > 0)
                            .Select(movie => new StoredTitle(
                                Id(movie!, "id"),
                                Id(movie!, "tmdbId"),
                                null,
                                movie!["title"]!.GetValue<string>(),
                                movie["sizeOnDisk"]!.GetValue<long>())),
                        .. series
                            .Where(show => Id(show!, "tmdbId") > 0)
                            .SelectMany(show => show!["seasons"]!.AsArray()
                                .Where(season => Id(season!, "seasonNumber") > 0
                                    && season!["statistics"]?["sizeOnDisk"]?.GetValue<long>() > 0)
                                .Select(season => ToSeason(show, season!)))
                    ]);
                return true;
            },
            cancellationToken);
        return stored;
    }

    /// <summary>
    /// Counts releases that the download manager would take if the file was not there already: they have
    /// a wanted quality and size, enough seeders, and are not blocked. A season needs whole-season releases.
    /// </summary>
    public async Task<bool?> CanDownloadAgainAsync(StoredTitle title, CancellationToken cancellationToken)
    {
        bool isMovie = title.SeasonNumber is null;
        int releases = 0;
        bool read = await RunAsync(
            async () =>
            {
                releases = (await SendAsync(
                        isMovie,
                        HttpMethod.Get,
                        isMovie
                            ? $"release?movieId={title.ManagerId}"
                            : $"release?seriesId={title.ManagerId}&seasonNumber={title.SeasonNumber}",
                        null,
                        cancellationToken))!
                    .AsArray()
                    .Where(release => isMovie
                        ? release!["mappedMovieId"]?.GetValue<int>() == title.ManagerId
                        : release!["mappedSeriesId"]?.GetValue<int>() == title.ManagerId
                            && release["mappedSeasonNumber"]?.GetValue<int>() == title.SeasonNumber
                            && release["fullSeason"]?.GetValue<bool>() == true)
                    .Where(release => release!["protocol"]?.GetValue<string>() == "usenet"
                        || release["seeders"]?.GetValue<int>() >= MinimumSeeders)
                    .Where(release => (release!["rejections"]?.AsArray() ?? [])
                        .All(reason => reason!.GetValue<string>().StartsWith("Existing file", StringComparison.Ordinal)))
                    .Select(release => release!["title"]!.GetValue<string>().ToUpperInvariant())
                    .Distinct()
                    .Count();
                return true;
            },
            cancellationToken);
        return read ? releases >= MinimumReleases : null;
    }

    public Task<bool> DeleteFilesAsync(StoredTitle title, CancellationToken cancellationToken)
    {
        return RunAsync(
            () => title.SeasonNumber is int season
                ? DeleteSeasonAsync(title.ManagerId, season, cancellationToken)
                : DeleteMovieAsync(title.ManagerId, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> DeleteMovieAsync(int id, CancellationToken cancellationToken)
    {
        if (await HasDownloadsAsync(true, $"movieId={id}", null, cancellationToken))
        {
            return false;
        }

        JsonObject movie = (await SendAsync(true, HttpMethod.Get, $"movie/{id}", null, cancellationToken))!.AsObject();
        int fileId = movie["movieFile"]!["id"]!.GetValue<int>();
        movie["monitored"] = false;
        await SendAsync(true, HttpMethod.Put, $"movie/{id}", movie, cancellationToken);
        JsonNode saved = (await SendAsync(true, HttpMethod.Get, $"movie/{id}", null, cancellationToken))!;
        if (saved["monitored"]!.GetValue<bool>())
        {
            return false;
        }

        await SendAsync(true, HttpMethod.Delete, $"moviefile/{fileId}", null, cancellationToken);
        return true;
    }

    private async Task<bool> DeleteSeasonAsync(int id, int seasonNumber, CancellationToken cancellationToken)
    {
        if (await HasDownloadsAsync(false, $"seriesId={id}", seasonNumber, cancellationToken))
        {
            return false;
        }

        JsonObject series = (await SendAsync(false, HttpMethod.Get, $"series/{id}", null, cancellationToken))!.AsObject();
        series["seasons"]!.AsArray().Single(season => Id(season!, "seasonNumber") == seasonNumber)!["monitored"] = false;
        await SendAsync(false, HttpMethod.Put, $"series/{id}", series, cancellationToken);
        string episodesPath = $"episode?seriesId={id}&seasonNumber={seasonNumber}";
        JsonArray episodes = (await SendAsync(false, HttpMethod.Get, episodesPath, null, cancellationToken))!.AsArray();
        await SendAsync(
            false,
            HttpMethod.Put,
            "episode/monitor",
            new JsonObject
            {
                ["episodeIds"] = new JsonArray(episodes.Select(episode => (JsonNode)Id(episode!, "id")).ToArray()),
                ["monitored"] = false
            },
            cancellationToken);
        episodes = (await SendAsync(false, HttpMethod.Get, episodesPath, null, cancellationToken))!.AsArray();
        if (episodes.Any(episode => episode!["monitored"]!.GetValue<bool>()))
        {
            return false;
        }

        JsonNode[] files = (await SendAsync(false, HttpMethod.Get, $"episodefile?seriesId={id}", null, cancellationToken))!
            .AsArray()
            .Where(file => Id(file!, "seasonNumber") == seasonNumber)
            .Select(file => (JsonNode)Id(file!, "id"))
            .ToArray();
        await SendAsync(
            false,
            HttpMethod.Delete,
            "episodefile/bulk",
            new JsonObject { ["episodeFileIds"] = new JsonArray(files) },
            cancellationToken);
        return true;
    }

    private async Task<bool> HasDownloadsAsync(
        bool isMovie,
        string filter,
        int? seasonNumber,
        CancellationToken cancellationToken)
    {
        return (await SendAsync(isMovie, HttpMethod.Get, $"queue/details?{filter}", null, cancellationToken))!
            .AsArray()
            .Any(item => seasonNumber is null || item!["seasonNumber"]?.GetValue<int>() == seasonNumber);
    }

    private static StoredTitle ToSeason(JsonNode show, JsonNode season)
    {
        JsonNode statistics = season["statistics"]!;
        int number = Id(season, "seasonNumber");
        int total = statistics["totalEpisodeCount"]?.GetValue<int>() ?? 0;
        return new StoredTitle(
            Id(show, "id"),
            Id(show, "tmdbId"),
            number,
            $"{show["title"]!.GetValue<string>()}, sezon {number}",
            statistics["sizeOnDisk"]!.GetValue<long>(),
            total > 0
                && statistics["episodeFileCount"]?.GetValue<int>() >= total
                && statistics["nextAiring"] is null,
            total);
    }

    private static bool IsInside(string path, string folder)
    {
        return path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);
    }

    private static int Id(JsonNode item, string name) => item[name]?.GetValue<int>() ?? 0;

    private async Task<bool> RunAsync(Func<Task<bool>> action, CancellationToken cancellationToken)
    {
        if (new[] { radarr.Value.BaseUrl, radarr.Value.ApiKey, sonarr.Value.BaseUrl, sonarr.Value.ApiKey }
            .Any(string.IsNullOrWhiteSpace))
        {
            return false;
        }

        try
        {
            return await action();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException
                or OperationCanceledException
                or JsonException
                or InvalidOperationException
                or ArgumentException
                or NullReferenceException)
        {
            logger.LogWarning(
                "Stored titles request failed ({ErrorType}, {StatusCode}).",
                exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode);
            return false;
        }
    }

    private async Task<JsonNode?> SendAsync(
        bool isMovie,
        HttpMethod method,
        string path,
        JsonNode? body,
        CancellationToken cancellationToken)
    {
        (string baseUrl, string apiKey) = isMovie
            ? (radarr.Value.BaseUrl, radarr.Value.ApiKey)
            : (sonarr.Value.BaseUrl, sonarr.Value.ApiKey);
        using HttpRequestMessage request = new(method, $"{baseUrl.TrimEnd('/')}/api/v3/{path}");
        request.Headers.Add("X-Api-Key", apiKey);
        request.Content = body is null ? null : JsonContent.Create(body);
        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        string content = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(content) ? null : JsonNode.Parse(content);
    }
}
