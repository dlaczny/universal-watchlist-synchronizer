using System.Net;
using System.Xml.Linq;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class PlexLibraryClient(
    HttpClient httpClient,
    IOptions<PlexOptions> options) : IPlexLibraryClient, ISeriesLibraryClient
{
    public async Task<IReadOnlyList<PlexLibrarySectionDto>> GetSectionsAsync(CancellationToken cancellationToken)
    {
        XDocument document = await GetXmlAsync("/library/sections", cancellationToken);

        return document.Root?
            .Elements("Directory")
            .Select(element => new PlexLibrarySectionDto(
                RequiredAttribute(element, "key"),
                RequiredAttribute(element, "type"),
                RequiredAttribute(element, "title")))
            .ToList()
            ?? throw new PlexParseException("Plex library sections response is missing MediaContainer.");
    }

    public async Task<IReadOnlyList<PlexMovieDto>> GetMoviesAsync(
        PlexLibrarySectionDto section,
        CancellationToken cancellationToken)
    {
        XDocument listing = await GetXmlAsync($"/library/sections/{Uri.EscapeDataString(section.Key)}/all?type=1", cancellationToken);
        List<XElement> videos = listing.Root?.Elements("Video").ToList()
            ?? throw new PlexParseException("Plex movie section response is missing MediaContainer.");

        string? serverId = await GetServerIdAsync(cancellationToken);
        List<PlexMovieDto> movies = [];
        foreach (XElement video in videos)
        {
            string ratingKey = RequiredAttribute(video, "ratingKey");
            XDocument metadata = await GetXmlAsync($"/library/metadata/{Uri.EscapeDataString(ratingKey)}", cancellationToken);
            XElement metadataVideo = metadata.Root?.Element("Video")
                ?? throw new PlexParseException($"Plex metadata response for ratingKey '{ratingKey}' is missing Video.");

            movies.Add(ToMovie(section, metadataVideo, serverId));
        }

        return movies;
    }

    public async Task<SeriesLibrary> GetSeriesAsync(CancellationToken cancellationToken)
    {
        Dictionary<LibraryEpisode, LibraryItem> episodes = [];
        foreach (PlexLibrarySectionDto section in await GetSectionsAsync(cancellationToken))
        {
            if (section.Type != "show")
            {
                continue;
            }

            string path = $"/library/sections/{Uri.EscapeDataString(section.Key)}/all";
            XDocument shows = await GetXmlAsync($"{path}?type=2&includeGuids=1", cancellationToken);
            Dictionary<string, int> tmdbIds = [];
            foreach (XElement show in shows.Root?.Elements("Directory") ?? [])
            {
                string? guid = show.Elements("Guid")
                    .Select(element => element.Attribute("id")?.Value)
                    .FirstOrDefault(id => id?.StartsWith("tmdb://", StringComparison.OrdinalIgnoreCase) == true);
                if (int.TryParse(guid?["tmdb://".Length..], out int tmdbId))
                {
                    tmdbIds[RequiredAttribute(show, "ratingKey")] = tmdbId;
                }
            }

            XDocument videos = await GetXmlAsync($"{path}?type=4", cancellationToken);
            foreach (XElement video in videos.Root?.Elements("Video") ?? [])
            {
                if (tmdbIds.TryGetValue(video.Attribute("grandparentRatingKey")?.Value ?? string.Empty, out int tmdbId)
                    && OptionalIntAttribute(video, "parentIndex") is int season
                    && OptionalIntAttribute(video, "index") is int episode)
                {
                    bool watched = OptionalIntAttribute(video, "viewCount") > 0;
                    episodes[new LibraryEpisode(tmdbId, season, episode)] = new LibraryItem(
                        RequiredAttribute(video, "ratingKey"),
                        watched && OptionalIntAttribute(video, "lastViewedAt") is int seconds
                            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                            : null,
                        OptionalIntAttribute(video, "addedAt") is int added
                            ? DateTimeOffset.FromUnixTimeSeconds(added)
                            : null);
                }
            }
        }

        return new SeriesLibrary(await GetServerIdAsync(cancellationToken), episodes);
    }

    /// <summary>
    /// Reads the server ID that Plex app links need. Links are optional, so a failure does not stop the sync.
    /// </summary>
    private async Task<string?> GetServerIdAsync(CancellationToken cancellationToken)
    {
        try
        {
            XDocument identity = await GetXmlAsync("/identity", cancellationToken);
            return identity.Root?.Attribute("machineIdentifier")?.Value;
        }
        catch (Exception exception) when (exception is PlexUnavailableException or PlexParseException)
        {
            return null;
        }
    }

    private async Task<XDocument> GetXmlAsync(string path, CancellationToken cancellationToken)
    {
        PlexOptions plexOptions = options.Value;
        if (string.IsNullOrWhiteSpace(plexOptions.Token))
        {
            throw new PlexUnavailableException("Plex token is not configured.");
        }

        string separator = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        string requestPath = $"{path}{separator}X-Plex-Token={Uri.EscapeDataString(plexOptions.Token)}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(requestPath, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new PlexUnavailableException("Plex could not be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PlexUnavailableException("Plex request timed out.", exception);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new PlexUnavailableException($"Plex returned HTTP {(int)response.StatusCode}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new PlexUnavailableException($"Plex returned HTTP {(int)response.StatusCode}.");
            }

            string content = await response.Content.ReadAsStringAsync(cancellationToken);
            try
            {
                return XDocument.Parse(content);
            }
            catch (System.Xml.XmlException exception)
            {
                throw new PlexParseException("Plex returned malformed XML.", exception);
            }
        }
    }

    private static PlexMovieDto ToMovie(PlexLibrarySectionDto section, XElement video, string? serverId)
    {
        string? imdbId = null;
        int? tmdbId = null;
        int? tvdbId = null;

        foreach (XElement guid in video.Elements("Guid"))
        {
            string? id = guid.Attribute("id")?.Value;
            if (id is null)
            {
                continue;
            }

            if (id.StartsWith("imdb://", StringComparison.OrdinalIgnoreCase))
            {
                imdbId = id["imdb://".Length..];
            }
            else if (id.StartsWith("tmdb://", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(id["tmdb://".Length..], out int parsedTmdbId))
            {
                tmdbId = parsedTmdbId;
            }
            else if (id.StartsWith("tvdb://", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(id["tvdb://".Length..], out int parsedTvdbId))
            {
                tvdbId = parsedTvdbId;
            }
        }

        return new PlexMovieDto(
            RequiredAttribute(video, "ratingKey"),
            RequiredAttribute(video, "title"),
            OptionalIntAttribute(video, "year"),
            section.Key,
            section.Title,
            video.Attribute("guid")?.Value,
            imdbId,
            tmdbId,
            tvdbId,
            default,
            video.Attribute("summary")?.Value,
            video.Attribute("thumb")?.Value,
            video.Attribute("art")?.Value,
            serverId)
        {
            Genres = video.Elements("Genre")
                .Select(genre => genre.Attribute("tag")?.Value)
                .Where(genre => !string.IsNullOrWhiteSpace(genre))
                .Select(genre => genre!)
                .ToArray(),
            RuntimeMinutes = OptionalIntAttribute(video, "duration") is int milliseconds and > 0
                ? (int)Math.Round(milliseconds / 60000d)
                : null,
            Watched = OptionalIntAttribute(video, "viewCount") > 0,
            AddedAt = OptionalIntAttribute(video, "addedAt") is int added
                ? DateTimeOffset.FromUnixTimeSeconds(added)
                : null
        };
    }

    private static string RequiredAttribute(XElement element, string name)
    {
        return element.Attribute(name)?.Value
            ?? throw new PlexParseException($"Plex XML is missing required '{name}' attribute.");
    }

    private static int? OptionalIntAttribute(XElement element, string name)
    {
        string? value = element.Attribute(name)?.Value;
        return int.TryParse(value, out int parsed) ? parsed : null;
    }
}
