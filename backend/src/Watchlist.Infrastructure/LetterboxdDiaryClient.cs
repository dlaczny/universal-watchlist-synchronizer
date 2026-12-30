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
    ILogger<LetterboxdDiaryClient> logger) : IMovieDiaryClient, IDiaryEntryClient
{
    private static readonly XNamespace Letterboxd = "https://letterboxd.com";
    private static readonly XNamespace Tmdb = "https://themoviedb.org";

    public async Task<IReadOnlyList<WatchedMovie>?> GetAsync(CancellationToken cancellationToken)
    {
        return (await GetEntriesAsync(cancellationToken))?.Select(ToMovie).ToArray();
    }

    public async Task<IReadOnlyList<DiaryEntry>?> GetEntriesAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.DiaryUrl))
        {
            return null;
        }

        try
        {
            XDocument feed = XDocument.Parse(await httpClient.GetStringAsync(options.Value.DiaryUrl, cancellationToken));
            return feed.Descendants("item").Select(ToEntry).OfType<DiaryEntry>().ToArray();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or XmlException)
        {
            logger.LogWarning("The Letterboxd diary cannot be read ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private static WatchedMovie ToMovie(DiaryEntry entry)
    {
        // A movie seen in a cinema may get its entry days later, when its file is already there. So the
        // time of the entry counts when it is later than the day, which counts to its end.
        DateTimeOffset day = new(entry.WatchedOn.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return new WatchedMovie(
            entry.TmdbId,
            new[] { entry.LoggedAt ?? DateTimeOffset.MinValue, day.AddDays(1).AddSeconds(-1) }.Max());
    }

    private static int? ToRating(string? stars)
    {
        return decimal.TryParse(stars, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            && value is >= 0.5m and <= 5
                ? (int)(value * 2)
                : null;
    }

    private static DiaryEntry? ToEntry(XElement item)
    {
        if (!int.TryParse(item.Element(Tmdb + "movieId")?.Value, out int tmdbId)
            || !DateOnly.TryParseExact(
                item.Element(Letterboxd + "watchedDate")?.Value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly watchedOn))
        {
            return null;
        }

        DateTimeOffset? loggedAt = DateTimeOffset.TryParse(
            item.Element("pubDate")?.Value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset time) ? time : null;
        // "letterboxd-watch-123" becomes "letterboxd-review-123" when a review is added.
        string? number = item.Element("guid")?.Value.Split('-')[^1];
        return new DiaryEntry(
            string.IsNullOrWhiteSpace(number) ? $"{tmdbId}-{watchedOn:yyyy-MM-dd}" : number,
            tmdbId,
            watchedOn,
            loggedAt,
            item.Element(Letterboxd + "rewatch")?.Value == "Yes")
        {
            Title = item.Element(Letterboxd + "filmTitle")?.Value,
            Rated = item.Element(Letterboxd + "memberRating") is not null,
            Rating = ToRating(item.Element(Letterboxd + "memberRating")?.Value)
        };
    }
}
