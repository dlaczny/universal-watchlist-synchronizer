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

    /// <summary>Answers of the indexers, null after a failure. The client lives as long as one run.</summary>
    private readonly Dictionary<string, JsonArray?> searches = [];

    public async Task<StoredTitles?> GetAsync(CancellationToken cancellationToken)
    {
        StoredTitles? stored = null;
        await RunAsync(
            async () =>
            {
                JsonArray movies = (await SendAsync(true, HttpMethod.Get, "movie", null, cancellationToken))!.AsArray();
                JsonArray series = (await SendAsync(false, HttpMethod.Get, "series", null, cancellationToken))!.AsArray();
                JsonArray disks = (await SendAsync(true, HttpMethod.Get, "diskspace", null, cancellationToken))!.AsArray();
                List<StoredTitle> episodes = [];
                foreach (JsonNode? show in series.Where(show => Id(show!, "tmdbId") > 0
                    && show!["statistics"]?["sizeOnDisk"]?.GetValue<long>() > 0))
                {
                    episodes.AddRange(await GetEpisodesAsync(show!, cancellationToken));
                }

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
                                Id(movie!["movieFile"]!, "id"),
                                Id(movie!, "tmdbId"),
                                null,
                                movie!["title"]!.GetValue<string>(),
                                movie["sizeOnDisk"]!.GetValue<long>())),
                        .. episodes
                    ])
                {
                    MissingMovies = movies
                        .Where(movie => movie!["hasFile"]?.GetValue<bool>() == false
                            && Id(movie, "tmdbId") > 0
                            && movie["added"] is not null)
                        .Select(movie => new MovieWithoutFile(
                            Id(movie!, "id"),
                            Id(movie!, "tmdbId"),
                            movie!["title"]!.GetValue<string>(),
                            movie["added"]!.GetValue<DateTimeOffset>()))
                        .ToArray()
                };
                return true;
            },
            cancellationToken);
        return stored;
    }

    /// <summary>
    /// Counts releases that the download manager would take if the file was not there already: they have
    /// a wanted quality and size, enough seeders, and are not blocked. For an episode, releases of the whole
    /// season count too.
    /// </summary>
    public async Task<bool?> CanDownloadAgainAsync(StoredTitle title, CancellationToken cancellationToken)
    {
        bool isMovie = title.SeasonNumber is null;
        int releases = 0;
        bool read = await RunAsync(
            async () =>
            {
                string path = isMovie
                    ? $"release?movieId={title.ManagerId}"
                    : $"release?seriesId={title.ManagerId}&seasonNumber={title.SeasonNumber}";
                if (!searches.TryGetValue(path, out JsonArray? found))
                {
                    searches[path] = null;
                    found = (await SendAsync(isMovie, HttpMethod.Get, path, null, cancellationToken))!.AsArray();
                    searches[path] = found;
                }

                releases = found!
                    .Where(release => isMovie
                        ? release!["mappedMovieId"]?.GetValue<int>() == title.ManagerId
                        : release!["mappedSeriesId"]?.GetValue<int>() == title.ManagerId
                            && release["mappedSeasonNumber"]?.GetValue<int>() == title.SeasonNumber
                            && (release["fullSeason"]?.GetValue<bool>() == true
                                || title.Episodes.All(number => (release["mappedEpisodeNumbers"]?.AsArray() ?? [])
                                    .Any(mapped => mapped!.GetValue<int>() == number))))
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

    public Task<bool> DeleteFilesAsync(StoredTitle title, bool onWatchlist, CancellationToken cancellationToken)
    {
        return RunAsync(
            () => title.SeasonNumber is null
                ? DeleteMovieAsync(title, onWatchlist, cancellationToken)
                : DeleteEpisodeAsync(title, cancellationToken),
            cancellationToken);
    }

    public Task<bool> RemoveMissingAsync(MovieWithoutFile title, CancellationToken cancellationToken)
    {
        return RunAsync(
            async () =>
            {
                JsonNode movie = (await SendAsync(
                    true, HttpMethod.Get, $"movie/{title.ManagerId}", null, cancellationToken))!;
                JsonArray queue = (await SendAsync(
                    true, HttpMethod.Get, $"queue/details?movieId={title.ManagerId}", null, cancellationToken))!.AsArray();
                if (queue.Count > 0
                    || Id(movie, "tmdbId") != title.TmdbId
                    || movie["hasFile"]?.GetValue<bool>() != false)
                {
                    return false;
                }

                await SendAsync(
                    true,
                    HttpMethod.Delete,
                    $"movie/{title.ManagerId}?deleteFiles=false&addImportExclusion=false",
                    null,
                    cancellationToken);
                logger.LogInformation("Removed watched movie {TmdbId} without a file from Radarr.", title.TmdbId);
                return true;
            },
            cancellationToken);
    }

    private async Task<bool> DeleteMovieAsync(StoredTitle title, bool onWatchlist, CancellationToken cancellationToken)
    {
        JsonNode movie = (await SendAsync(
            true, HttpMethod.Get, $"movie/{title.ManagerId}", null, cancellationToken))!;
        JsonArray queue = (await SendAsync(
            true, HttpMethod.Get, $"queue/details?movieId={title.ManagerId}", null, cancellationToken))!.AsArray();
        if (queue.Count > 0 || Id(movie, "tmdbId") != title.TmdbId || Id(movie["movieFile"]!, "id") != title.FileId)
        {
            return false;
        }

        // Excluded only from lists: the user can still download it again in the app.
        await SendAsync(
            true,
            HttpMethod.Delete,
            $"movie/{title.ManagerId}?deleteFiles=true&addImportExclusion={(onWatchlist ? "true" : "false")}",
            null,
            cancellationToken);
        return true;
    }

    private async Task<bool> DeleteEpisodeAsync(StoredTitle title, CancellationToken cancellationToken)
    {
        string path = $"episode?seriesId={title.ManagerId}&seasonNumber={title.SeasonNumber}";
        JsonNode[] episodes = await GetFileEpisodesAsync(path, title.FileId, cancellationToken);
        JsonArray queue = (await SendAsync(
            false, HttpMethod.Get, $"queue/details?seriesId={title.ManagerId}", null, cancellationToken))!.AsArray();
        if (queue.Any(item => Id(item!, "seasonNumber") == title.SeasonNumber)
            || !episodes.Select(episode => Id(episode, "episodeNumber")).Order().SequenceEqual(title.Episodes))
        {
            return false;
        }

        await SendAsync(
            false,
            HttpMethod.Put,
            "episode/monitor",
            new JsonObject
            {
                ["episodeIds"] = new JsonArray(episodes.Select(episode => (JsonNode)Id(episode, "id")).ToArray()),
                ["monitored"] = false
            },
            cancellationToken);
        episodes = await GetFileEpisodesAsync(path, title.FileId, cancellationToken);
        if (episodes.Length == 0 || episodes.Any(episode => episode["monitored"]!.GetValue<bool>()))
        {
            return false;
        }

        await SendAsync(false, HttpMethod.Delete, $"episodefile/{title.FileId}", null, cancellationToken);
        return true;
    }

    private async Task<JsonNode[]> GetFileEpisodesAsync(string path, int fileId, CancellationToken cancellationToken)
    {
        return (await SendAsync(false, HttpMethod.Get, path, null, cancellationToken))!
            .AsArray()
            .Where(episode => Id(episode!, "episodeFileId") == fileId)
            .Select(episode => episode!)
            .ToArray();
    }

    /// <summary>One title for each episode file. Specials are left out.</summary>
    private async Task<IEnumerable<StoredTitle>> GetEpisodesAsync(JsonNode show, CancellationToken cancellationToken)
    {
        int seriesId = Id(show, "id");
        JsonArray episodes = (await SendAsync(
            false, HttpMethod.Get, $"episode?seriesId={seriesId}", null, cancellationToken))!.AsArray();
        Dictionary<int, long> sizes = (await SendAsync(
                false, HttpMethod.Get, $"episodefile?seriesId={seriesId}", null, cancellationToken))!
            .AsArray()
            .ToDictionary(file => Id(file!, "id"), file => file!["size"]!.GetValue<long>());
        return episodes
            .Where(episode => Id(episode!, "seasonNumber") > 0 && sizes.ContainsKey(Id(episode!, "episodeFileId")))
            .GroupBy(episode => (File: Id(episode!, "episodeFileId"), Season: Id(episode!, "seasonNumber")))
            .Select(file =>
            {
                int[] numbers = file.Select(episode => Id(episode!, "episodeNumber")).Order().ToArray();
                return new StoredTitle(
                    seriesId,
                    file.Key.File,
                    Id(show, "tmdbId"),
                    file.Key.Season,
                    $"{show["title"]!.GetValue<string>()} S{file.Key.Season}{string.Concat(numbers.Select(number => $"E{number}"))}",
                    sizes[file.Key.File])
                {
                    Episodes = numbers
                };
            })
            .ToArray();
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
