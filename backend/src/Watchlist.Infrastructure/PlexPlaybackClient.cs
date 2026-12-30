using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads what the owner of the Plex token played and where playback stopped.</summary>
public sealed class PlexPlaybackClient(
    HttpClient httpClient,
    IOptions<PlexOptions> options,
    ILogger<PlexPlaybackClient> logger) : IPlaybackClient
{
    public async Task<PlaybackLibrary?> GetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.BaseUrl) || string.IsNullOrWhiteSpace(options.Value.Token))
        {
            return null;
        }

        try
        {
            List<(int, PlaybackItem)> movies = [];
            List<(LibraryEpisode, PlaybackItem)> episodes = [];
            XElement sections = await ReadAsync("/library/sections", cancellationToken);
            foreach (XElement section in sections.Elements("Directory"))
            {
                string path = $"/library/sections/{Uri.EscapeDataString(section.Attribute("key")!.Value)}/all";
                if (section.Attribute("type")?.Value == "movie")
                {
                    foreach (XElement video in (await ReadAsync($"{path}?type=1&includeGuids=1", cancellationToken))
                        .Elements("Video"))
                    {
                        if (TmdbId(video) is int tmdbId)
                        {
                            movies.Add((tmdbId, ToItem(video)));
                        }
                    }
                }
                else if (section.Attribute("type")?.Value == "show")
                {
                    Dictionary<string, int?> shows = (await ReadAsync($"{path}?type=2&includeGuids=1", cancellationToken))
                        .Elements("Directory")
                        .ToDictionary(show => show.Attribute("ratingKey")!.Value, TmdbId);
                    foreach (XElement video in (await ReadAsync($"{path}?type=4", cancellationToken)).Elements("Video"))
                    {
                        if (shows.GetValueOrDefault(video.Attribute("grandparentRatingKey")?.Value ?? "") is int tmdbId
                            && Number(video, "parentIndex") is long season
                            && Number(video, "index") is long episode)
                        {
                            episodes.Add((new LibraryEpisode(tmdbId, (int)season, (int)episode), ToItem(video)));
                        }
                    }
                }
            }

            return new PlaybackLibrary(
                movies.ToLookup(entry => entry.Item1, entry => entry.Item2),
                episodes.ToLookup(entry => entry.Item1, entry => entry.Item2));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException
                or OperationCanceledException
                or XmlException
                or ArgumentException
                or NullReferenceException)
        {
            logger.LogWarning("Plex plays cannot be read ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    /// <summary>Playback that stopped after this part of a title stopped during the credits.</summary>
    private const double CreditsPart = 0.8;

    private static PlaybackItem ToItem(XElement video)
    {
        long offset = Number(video, "viewOffset") ?? 0;
        long? duration = Number(video, "duration");
        bool inProgress = offset > 0 && !(offset >= CreditsPart * duration);
        return new PlaybackItem(
            Time(video, "addedAt"),
            Time(video, "lastViewedAt"),
            Number(video, "viewCount") > 0,
            inProgress)
        {
            Title = video.Attribute("title")?.Value,
            Stop = inProgress && duration is long length
                ? new PlaybackStop(video.Attribute("title")?.Value, offset, length)
                : null
        };
    }

    private static int? TmdbId(XElement title)
    {
        string? guid = title.Elements("Guid")
            .Select(element => element.Attribute("id")?.Value)
            .FirstOrDefault(id => id?.StartsWith("tmdb://", StringComparison.OrdinalIgnoreCase) == true);
        return int.TryParse(guid?["tmdb://".Length..], out int tmdbId) ? tmdbId : null;
    }

    private static DateTimeOffset? Time(XElement element, string name)
    {
        return Number(element, name) is long seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    private static long? Number(XElement element, string name)
    {
        return long.TryParse(element.Attribute(name)?.Value, out long value) ? value : null;
    }

    private async Task<XElement> ReadAsync(string path, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, options.Value.BaseUrl.TrimEnd('/') + path);
        request.Headers.Add("X-Plex-Token", options.Value.Token);
        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return XDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)).Root!;
    }
}
