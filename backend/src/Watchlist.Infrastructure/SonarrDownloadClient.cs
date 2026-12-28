using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>
/// Requests single seasons in Sonarr. A new series is added with only the requested season
/// monitored, so a request never downloads the whole show.
/// </summary>
public sealed class SonarrDownloadClient(
    HttpClient httpClient,
    IOptions<SonarrOptions> options,
    ILogger<SonarrDownloadClient> logger) : ISeriesDownloadClient
{
    public async Task<SeriesDownloadPreviewResult> PreviewAsync(int tmdbId, CancellationToken cancellationToken)
    {
        SeriesDownloadPreview? preview = null;
        SeriesDownloadResult result = await RunAsync(
            async () =>
            {
                JsonObject? series = await FindAsync(tmdbId, cancellationToken);
                if (series is null)
                {
                    return SeriesDownloadResult.NotFound;
                }

                bool exists = IsInSonarr(series);
                (int profileId, string rootFolder) = exists
                    ? (series["qualityProfileId"]!.GetValue<int>(), series["rootFolderPath"]!.GetValue<string>())
                    : await GetAddSettingsAsync(cancellationToken);
                JsonNode profile = (await SendAsync(
                    HttpMethod.Get,
                    $"qualityprofile/{profileId}",
                    null,
                    cancellationToken))!;
                preview = new SeriesDownloadPreview(
                    tmdbId,
                    series["tvdbId"]!.GetValue<int>(),
                    series["title"]!.GetValue<string>(),
                    series["year"]?.GetValue<int>() is int year and > 0 ? year : null,
                    exists,
                    profile["name"]!.GetValue<string>(),
                    rootFolder,
                    RegularSeasons(series).Select(season => ToPreview(season, exists)).ToArray());
                return SeriesDownloadResult.Added;
            },
            cancellationToken);
        return new SeriesDownloadPreviewResult(preview, preview is null ? result : null);
    }

    public Task<SeriesDownloadResult> RequestSeasonAsync(
        int tmdbId,
        int seasonNumber,
        CancellationToken cancellationToken)
    {
        return RunAsync(
            async () =>
            {
                JsonObject? series = await FindAsync(tmdbId, cancellationToken);
                JsonObject? season = series is null
                    ? null
                    : RegularSeasons(series).FirstOrDefault(candidate => SeasonNumber(candidate) == seasonNumber);
                if (series is null || season is null)
                {
                    return SeriesDownloadResult.NotFound;
                }

                return IsInSonarr(series)
                    ? await SearchSeasonAsync(series, season, cancellationToken)
                    : await AddAsync(series, season, cancellationToken);
            },
            cancellationToken);
    }

    private async Task<SeriesDownloadResult> AddAsync(
        JsonObject series,
        JsonObject requestedSeason,
        CancellationToken cancellationToken)
    {
        (int profileId, string rootFolder) = await GetAddSettingsAsync(cancellationToken);
        MonitorOnly(series, requestedSeason);
        series["qualityProfileId"] = profileId;
        series["rootFolderPath"] = rootFolder;
        series["seasonFolder"] = true;
        series["monitored"] = true;
        series["monitorNewItems"] = "none";

        // Without "monitor", Sonarr keeps the season flags above.
        series["addOptions"] = new JsonObject
        {
            ["ignoreEpisodesWithFiles"] = true,
            ["searchForMissingEpisodes"] = true
        };
        await SendAsync(HttpMethod.Post, "series", series, cancellationToken);
        return SeriesDownloadResult.Added;
    }

    private async Task<SeriesDownloadResult> SearchSeasonAsync(
        JsonObject series,
        JsonObject season,
        CancellationToken cancellationToken)
    {
        if (ToPreview(season, true).Complete)
        {
            return SeriesDownloadResult.AlreadyDownloaded;
        }

        int id = series["id"]!.GetValue<int>();
        bool seriesMonitored = IsMonitored(series);
        if (!seriesMonitored || !IsMonitored(season))
        {
            if (seriesMonitored)
            {
                season["monitored"] = true;
            }
            else
            {
                // Turning the series on must not start its other seasons.
                MonitorOnly(series, season);
                series["monitored"] = true;
            }

            await SendAsync(HttpMethod.Put, $"series/{id}", series, cancellationToken);
        }

        await SendAsync(
            HttpMethod.Post,
            "command",
            new JsonObject
            {
                ["name"] = "SeasonSearch",
                ["seriesId"] = id,
                ["seasonNumber"] = SeasonNumber(season)
            },
            cancellationToken);
        return SeriesDownloadResult.SearchStarted;
    }

    /// <summary>Returns the series from Sonarr, or its description when it is not there yet.</summary>
    private async Task<JsonObject?> FindAsync(int tmdbId, CancellationToken cancellationToken)
    {
        JsonObject? found = (await SendAsync(
                HttpMethod.Get,
                $"series/lookup?term=tmdb:{tmdbId}",
                null,
                cancellationToken))!
            .AsArray()
            .Select(node => node!.AsObject())
            .FirstOrDefault(series => series["tmdbId"]?.GetValue<int>() == tmdbId
                && series["tvdbId"]?.GetValue<int>() > 0);
        return found is not null && IsInSonarr(found)
            ? (await SendAsync(HttpMethod.Get, $"series/{found["id"]}", null, cancellationToken))!.AsObject()
            : found;
    }

    private async Task<(int ProfileId, string RootFolder)> GetAddSettingsAsync(CancellationToken cancellationToken)
    {
        JsonObject[] series = (await SendAsync(HttpMethod.Get, "series", null, cancellationToken))!
            .AsArray()
            .Select(node => node!.AsObject())
            .ToArray();
        if (series.Length == 0)
        {
            throw new InvalidOperationException("Sonarr has no series to copy settings from.");
        }

        return (
            options.Value.QualityProfileId ?? MostCommon(series, "qualityProfileId").GetValue<int>(),
            MostCommon(series, "rootFolderPath").GetValue<string>());
    }

    private static JsonNode MostCommon(IEnumerable<JsonObject> series, string property)
    {
        return series
            .GroupBy(item => item[property]!.ToJsonString())
            .OrderByDescending(group => group.Count())
            .First()
            .First()[property]!;
    }

    private static SeriesSeasonPreview ToPreview(JsonObject season, bool exists)
    {
        JsonNode? statistics = season["statistics"];
        int? downloaded = statistics?["episodeFileCount"]?.GetValue<int>();
        int? total = statistics?["totalEpisodeCount"]?.GetValue<int>();
        return new SeriesSeasonPreview(
            SeasonNumber(season),
            exists && IsMonitored(season),
            downloaded,
            total,
            total > 0 && downloaded >= total);
    }

    private static IEnumerable<JsonObject> RegularSeasons(JsonObject series)
    {
        return series["seasons"]!
            .AsArray()
            .Select(node => node!.AsObject())
            .Where(season => SeasonNumber(season) > 0);
    }

    private static void MonitorOnly(JsonObject series, JsonObject requestedSeason)
    {
        foreach (JsonNode? season in series["seasons"]!.AsArray())
        {
            season!["monitored"] = ReferenceEquals(season, requestedSeason);
        }
    }

    private static int SeasonNumber(JsonObject season) => season["seasonNumber"]!.GetValue<int>();

    private static bool IsMonitored(JsonObject item) => item["monitored"]?.GetValue<bool>() == true;

    private static bool IsInSonarr(JsonObject series) => series["id"]?.GetValue<int>() > 0;

    private async Task<SeriesDownloadResult> RunAsync(
        Func<Task<SeriesDownloadResult>> action,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.BaseUrl) || string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            return SeriesDownloadResult.NotConfigured;
        }

        try
        {
            return await action();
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
                "Sonarr request failed ({ErrorType}, {StatusCode}).",
                exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode);
            return SeriesDownloadResult.Unavailable;
        }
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
