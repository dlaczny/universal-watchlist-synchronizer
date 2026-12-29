using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads the public Letterboxd feed, which has the latest diary entries with their dates.</summary>
public sealed class LetterboxdDiaryClient(
    HttpClient httpClient,
    IOptions<LetterboxdOptions> options,
    ILogger<LetterboxdDiaryClient> logger) : IMovieDiaryClient
{
    private static readonly XNamespace Letterboxd = "https://letterboxd.com";
    private static readonly XNamespace Tmdb = "https://themoviedb.org";

    public async Task<IReadOnlyList<WatchedMovie>?> GetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.DiaryUrl))
        {
            return null;
        }

        try
        {
            XDocument feed = XDocument.Parse(await httpClient.GetStringAsync(options.Value.DiaryUrl, cancellationToken));
            return feed.Descendants("item").Select(ToMovie).OfType<WatchedMovie>().ToArray();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or XmlException)
        {
            logger.LogWarning("The Letterboxd diary cannot be read ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private static WatchedMovie? ToMovie(XElement item)
    {
        // The feed has only the day, so the movie counts as watched at its end.
        return int.TryParse(item.Element(Tmdb + "movieId")?.Value, out int tmdbId)
            && DateTimeOffset.TryParseExact(
                item.Element(Letterboxd + "watchedDate")?.Value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out DateTimeOffset day)
                    ? new WatchedMovie(tmdbId, day.AddDays(1).AddSeconds(-1))
                    : null;
    }
}
