using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Finds the title that a streaming app played. This is a trial: results are only listed, and nothing is
/// saved to Trakt.
/// </summary>
public sealed partial class VodPlayRecognizer(IVodCatalog catalog, ITvShowReadRepository tvRepository)
{
    public const string HboMax = "com.wbd.stream";
    public const string PrimeVideo = "com.amazon.amazonvideo.livingroom";
    public const string PrimeVideoPhone = "com.amazon.avod.thirdpartyclient";
    public const string SkyShowtime = "com.skyshowtime.skyshowtime.google";
    public const string DisneyPlus = "com.disney.disneyplus";
    public const string Crunchyroll = "com.crunchyroll.crunchyroid";

    public static readonly IReadOnlySet<string> Apps = new HashSet<string>
    {
        HboMax, PrimeVideo, PrimeVideoPhone, SkyShowtime, DisneyPlus, Crunchyroll
    };

    private const int PrimeProviderId = 119;
    private const int SkyShowtimeProviderId = 1773;
    private const double WatchedShare = 0.9;

    /// <summary>How many popular series are searched besides the series that the user follows.</summary>
    private const int PopularShows = 100;
    private const int MaximumMatches = 5;

    public async Task<VodPlay> RecognizeAsync(VodPlayReport report, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<int, TvShow> followed = await GetFollowedAsync(cancellationToken);
        (IReadOnlyList<VodMatch> matches, bool exact) = report.App switch
        {
            PrimeVideo or PrimeVideoPhone => await FindByLinkAsync(report, followed, cancellationToken),
            SkyShowtime => await FindByEpisodeTitleAsync(report, followed, cancellationToken),
            DisneyPlus => await FindDisneyAsync(report, cancellationToken),
            HboMax => await FindByNamesAsync(report.DisplaySubtitle, report.Title, report, cancellationToken),
            Crunchyroll => await FindByNamesAsync(
                Same(report.Title, report.DisplayTitle) ? null : report.Title,
                report.DisplayTitle ?? report.Title,
                report,
                cancellationToken),
            _ => ([], false)
        };

        matches = KeepKnownNumbering(KeepSameLength(matches.Distinct().ToArray(), report), followed);
        VodPlayStatus status = matches.Count switch
        {
            0 => VodPlayStatus.Unknown,
            1 when exact && HasSimilarLength(matches[0], report) => VodPlayStatus.Certain,
            _ => VodPlayStatus.Uncertain
        };
        if (status != VodPlayStatus.Unknown && !IsWatched(report, matches))
        {
            status = VodPlayStatus.Unfinished;
        }

        return new VodPlay(report, status, matches.Take(MaximumMatches).ToArray());
    }

    /// <summary>"S1:O1 Pilot": the only service that says the numbers.</summary>
    private async Task<(IReadOnlyList<VodMatch>, bool)> FindDisneyAsync(
        VodPlayReport report,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(report.DisplaySubtitle))
        {
            return (await FindMoviesAsync(report.Title, cancellationToken), true);
        }

        Match numbers = EpisodeNumbers().Match(report.DisplaySubtitle);
        if (!numbers.Success || string.IsNullOrWhiteSpace(report.Title))
        {
            return ([], false);
        }

        int season = int.Parse(numbers.Groups[1].Value, CultureInfo.InvariantCulture);
        int number = int.Parse(numbers.Groups[2].Value, CultureInfo.InvariantCulture);
        string episodeTitle = numbers.Groups[3].Value;
        VodMatch[] matches = (await FindShowsAsync(report.Title, cancellationToken))
            .SelectMany(show => show.Episodes
                .Where(episode => episode.SeasonNumber == season && episode.EpisodeNumber == number)
                .Select(episode => ToMatch(show, episode)))
            .ToArray();
        VodMatch[] sameTitle = matches.Where(match => Same(match.EpisodeTitle, episodeTitle)).ToArray();
        return (sameTitle.Length > 0 ? sameTitle : matches, true);
    }

    /// <summary>The app says the series and the title of the episode, or only the title of a movie.</summary>
    private async Task<(IReadOnlyList<VodMatch>, bool)> FindByNamesAsync(
        string? series,
        string? title,
        VodPlayReport report,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(series))
        {
            return (await FindMoviesAsync(title, cancellationToken), true);
        }

        return ((await FindShowsAsync(series, cancellationToken))
            .SelectMany(show => EpisodesNamed(show, title))
            .ToArray(), true);
    }

    /// <summary>SkyShowtime does not say the series, so the title must be found among all its series.</summary>
    private async Task<(IReadOnlyList<VodMatch>, bool)> FindByEpisodeTitleAsync(
        VodPlayReport report,
        IReadOnlyDictionary<int, TvShow> followed,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(report.Title))
        {
            return ([], false);
        }

        List<VodMatch> matches = [.. await FindMoviesAsync(report.Title, cancellationToken)];
        await foreach (VodShow show in GetServiceShowsAsync(SkyShowtimeProviderId, followed, cancellationToken))
        {
            matches.AddRange(EpisodesNamed(show, report.Title));
        }

        // "Episode 4" fits many series, also ones that were not searched.
        return (matches, !GenericEpisodeTitle().IsMatch(report.Title));
    }

    /// <summary>Prime Video says only its own ID, which is also a part of the web links.</summary>
    private async Task<(IReadOnlyList<VodMatch>, bool)> FindByLinkAsync(
        VodPlayReport report,
        IReadOnlyDictionary<int, TvShow> followed,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(report.MediaId))
        {
            return ([], false);
        }

        await foreach (VodShow show in GetServiceShowsAsync(PrimeProviderId, followed, cancellationToken))
        {
            VodMatch[] episodes = show.Episodes
                .Where(episode => HasLink(episode.Links, report.MediaId))
                .Select(episode => ToMatch(show, episode))
                .ToArray();
            if (episodes.Length > 0)
            {
                return (episodes, true);
            }
        }

        await foreach (VodMovie movie in catalog.GetServiceMoviesAsync(PrimeProviderId, cancellationToken))
        {
            if (HasLink(movie.Links, report.MediaId))
            {
                return ([ToMatch(movie)], true);
            }
        }

        return ([], false);
    }

    /// <summary>Series that the user follows come first, then the popular ones.</summary>
    private async IAsyncEnumerable<VodShow> GetServiceShowsAsync(
        int providerId,
        IReadOnlyDictionary<int, TvShow> followed,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IReadOnlyList<VodShowReference> shows = await catalog.GetServiceShowsAsync(providerId, cancellationToken);
        foreach (VodShowReference reference in shows
            .Where(show => followed.ContainsKey(show.TmdbId))
            .Concat(shows.Where(show => !followed.ContainsKey(show.TmdbId)).Take(PopularShows)))
        {
            if (await catalog.GetShowAsync(reference.Id, cancellationToken) is { } show)
            {
                yield return show;
            }
        }
    }

    private async Task<IReadOnlyList<VodShow>> FindShowsAsync(string title, CancellationToken cancellationToken)
    {
        return (await catalog.FindShowsAsync(title, cancellationToken))
            .Where(show => show.Titles.Any(name => Same(name, title)))
            .ToArray();
    }

    private async Task<IReadOnlyList<VodMatch>> FindMoviesAsync(string? title, CancellationToken cancellationToken)
    {
        return string.IsNullOrWhiteSpace(title)
            ? []
            : (await catalog.FindMoviesAsync(title, cancellationToken))
                .Where(movie => movie.Titles.Any(name => Same(name, title)))
                .Select(ToMatch)
                .ToArray();
    }

    private static IEnumerable<VodMatch> EpisodesNamed(VodShow show, string? title)
    {
        return show.Episodes
            .Where(episode => episode.Titles.Any(name => Same(name, title)))
            .Select(episode => ToMatch(show, episode));
    }

    /// <summary>The length decides only when it leaves at least one title.</summary>
    private static IReadOnlyList<VodMatch> KeepSameLength(IReadOnlyList<VodMatch> matches, VodPlayReport report)
    {
        VodMatch[] similar = matches.Where(match => HasSimilarLength(match, report)).ToArray();
        return similar.Length > 0 ? similar : matches;
    }

    /// <summary>The catalog can list one episode twice, with its number in the season and in the series.</summary>
    private static IReadOnlyList<VodMatch> KeepKnownNumbering(
        IReadOnlyList<VodMatch> matches,
        IReadOnlyDictionary<int, TvShow> followed)
    {
        if (matches.Count < 2
            || matches.Select(match => (match.IsSeries, match.TmdbId)).Distinct().Count() > 1
            || !followed.TryGetValue(matches[0].TmdbId, out TvShow? show)
            || !matches[0].IsSeries)
        {
            return matches;
        }

        VodMatch[] known = matches
            .Where(match => show.Seasons.Any(season => season.Episodes.Any(episode =>
                episode.SeasonNumber == match.SeasonNumber && episode.EpisodeNumber == match.EpisodeNumber)))
            .ToArray();
        return known.Length > 0 ? known : matches;
    }

    /// <summary>Catalogs round the length and services cut the credits, so a few minutes do not matter.</summary>
    private static bool HasSimilarLength(VodMatch match, VodPlayReport report)
    {
        return report.DurationSeconds is not int seconds
            || match.RuntimeMinutes is not int minutes
            || Math.Abs(seconds / 60d - minutes) <= Math.Max(5, minutes * 0.1);
    }

    private static bool IsWatched(VodPlayReport report, IReadOnlyList<VodMatch> matches)
    {
        // Without any length nobody can tell, so the title counts as not finished.
        double? length = report.DurationSeconds ?? matches.Max(match => match.RuntimeMinutes) * 60d;
        return length > 0 && report.PositionSeconds >= length * WatchedShare;
    }

    private async Task<IReadOnlyDictionary<int, TvShow>> GetFollowedAsync(CancellationToken cancellationToken)
    {
        PublishedTvGeneration? generation = await tvRepository.GetPublishedAsync(cancellationToken);
        return (generation?.Shows ?? [])
            .Where(show => show.TmdbId is not null)
            .DistinctBy(show => show.TmdbId)
            .ToDictionary(show => show.TmdbId!.Value);
    }

    private static VodMatch ToMatch(VodShow show, VodEpisode episode)
    {
        return new VodMatch(
            true,
            show.TmdbId,
            show.Titles[0],
            episode.SeasonNumber,
            episode.EpisodeNumber,
            episode.Titles.FirstOrDefault(),
            episode.RuntimeMinutes);
    }

    private static VodMatch ToMatch(VodMovie movie)
    {
        return new VodMatch(false, movie.TmdbId, movie.Titles[0], null, null, null, movie.RuntimeMinutes);
    }

    private static bool HasLink(IReadOnlyList<string> links, string mediaId)
    {
        return links.Any(link => link.Contains(mediaId, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Same(string? first, string? second)
    {
        string normalized = Normalize(first);
        return normalized.Length > 0 && normalized == Normalize(second);
    }

    /// <summary>Services differ in case, accents, and punctuation.</summary>
    private static string Normalize(string? text)
    {
        StringBuilder letters = new();
        foreach (char character in (text ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(character))
            {
                letters.Append(char.ToLowerInvariant(character));
            }
        }

        return letters.ToString();
    }

    [GeneratedRegex(@"^\s*\p{L}+\s*(\d{1,4})\s*:\s*\p{L}+\s*(\d{1,4})\s*(.*)$")]
    private static partial Regex EpisodeNumbers();

    [GeneratedRegex(@"^\W*(odcinek|odc|epizod|episode|część|part|pilot|chapter|rozdział)?\W*\d*\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericEpisodeTitle();
}
