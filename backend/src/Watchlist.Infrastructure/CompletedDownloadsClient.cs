using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads complete movies from Radarr and complete seasons from Sonarr.</summary>
public sealed class CompletedDownloadsClient(
    HttpClient httpClient,
    IOptions<RadarrOptions> radarr,
    IOptions<SonarrOptions> sonarr,
    ILogger<CompletedDownloadsClient> logger) : ICompletedDownloadsClient
{
    public async Task<IReadOnlyList<CompletedDownload>?> GetAsync(CancellationToken cancellationToken)
    {
        if (new[] { radarr.Value.BaseUrl, radarr.Value.ApiKey, sonarr.Value.BaseUrl, sonarr.Value.ApiKey }
            .Any(string.IsNullOrWhiteSpace))
        {
            return null;
        }

        try
        {
            JsonArray movies = await ReadAsync(radarr.Value.BaseUrl, "movie", radarr.Value.ApiKey, cancellationToken);
            JsonArray series = await ReadAsync(sonarr.Value.BaseUrl, "series", sonarr.Value.ApiKey, cancellationToken);
            return
            [
                .. movies
                    .Where(movie => movie!["hasFile"]?.GetValue<bool>() == true && TmdbId(movie) > 0)
                    .Select(movie => new CompletedDownload(TmdbId(movie!), Title(movie!))),
                .. series
                    .Where(show => TmdbId(show!) > 0)
                    .SelectMany(show => show!["seasons"]!.AsArray()
                        .Where(IsComplete)
                        .Select(season => new CompletedDownload(
                            TmdbId(show),
                            Title(show),
                            season!["seasonNumber"]!.GetValue<int>())))
            ];
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException
                or OperationCanceledException
                or JsonException
                or InvalidOperationException
                or NullReferenceException)
        {
            logger.LogWarning("Finished downloads cannot be read ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private static bool IsComplete(JsonNode? season)
    {
        JsonNode? statistics = season!["statistics"];
        int total = statistics?["totalEpisodeCount"]?.GetValue<int>() ?? 0;
        return season["seasonNumber"]!.GetValue<int>() > 0
            && total > 0
            && statistics!["episodeFileCount"]?.GetValue<int>() >= total
            && statistics["nextAiring"] is null;
    }

    private static int TmdbId(JsonNode title)
    {
        return title["tmdbId"]?.GetValue<int>() ?? 0;
    }

    private static string Title(JsonNode title)
    {
        return title["title"]!.GetValue<string>();
    }

    private async Task<JsonArray> ReadAsync(
        string baseUrl,
        string path,
        string apiKey,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/api/v3/{path}");
        request.Headers.Add("X-Api-Key", apiKey);
        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!.AsArray();
    }
}
