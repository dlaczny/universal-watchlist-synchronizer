using System.Globalization;
using System.Text;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>One movie from a streaming catalog.</summary>
public sealed record StreamingCatalogMovie(
    int TmdbId,
    string Title,
    string? OriginalTitle,
    int? Year,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    int? RuntimeMinutes,
    IReadOnlyList<string> Genres,
    MovieRatings Ratings,
    IReadOnlyList<StreamingLink> Links)
{
    /// <summary>Title in the search language, when it differs from the shown one.</summary>
    public string? LocalizedTitle { get; init; }
}

public interface IStreamingCatalogClient
{
    /// <summary>
    /// Finds movies by title, first those on the given services. Movies on none of them have no links.
    /// Returns null when the catalog cannot be read.
    /// </summary>
    Task<IReadOnlyList<StreamingCatalogMovie>?> SearchAsync(
        string query,
        string region,
        IReadOnlyList<int> providerIds,
        CancellationToken cancellationToken);
}

/// <summary>
/// Searches the chosen streaming services. A movie that is already on the watchlist or in Plex
/// is returned as that item, so a localized title finds it too.
/// </summary>
public sealed class StreamingSearchService(
    IStreamingCatalogClient catalogClient,
    IMovieSearchClient movieSearchClient,
    IEnumerable<IMovieRatingsSource> ratingsSources,
    WatchlistQueryService queryService,
    StreamingServiceSelectionService selectionService,
    TmdbEnrichmentSettings settings)
{
    public const int MinimumQueryLength = 2;

    public const string NotOnWatchlist = "not_on_watchlist";

    public async Task<IReadOnlyList<WatchlistItemDto>?> SearchAsync(
        string query,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<int> providerIds = await selectionService.GetSelectedIdsAsync(cancellationToken);
        IReadOnlyList<StreamingCatalogMovie>? movies = await catalogClient.SearchAsync(
            query,
            settings.ProviderRegion,
            providerIds,
            cancellationToken);
        if (movies is null)
        {
            return null;
        }

        // The catalog also returns loosely related titles, which would only be noise.
        string[] words = GetWords(query);
        ILookup<int, WatchlistItemDto> known = await GetKnownMoviesAsync(cancellationToken);
        return movies
            .Where(movie => MatchesEveryWord(movie, words))
            .DistinctBy(movie => movie.TmdbId)
            .OrderByDescending(movie => HasTitle(movie, words))
            .Select(movie => known[movie.TmdbId].FirstOrDefault()
                ?? (movie.Links.Count > 0 ? ToDto(movie, "vod", "justwatch") : null))
            .Where(item => item is not null)
            .Select(item => item!)
            .ToArray();
    }

    /// <summary>Finds any movie, also one that is on no chosen service and not in Plex.</summary>
    public async Task<IReadOnlyList<WatchlistItemDto>?> SearchEverywhereAsync(
        string query,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<StreamingCatalogMovie>? movies =
            await movieSearchClient.SearchAsync(query, cancellationToken);
        if (movies is null)
        {
            return null;
        }

        string[] words = GetWords(query);
        ILookup<int, WatchlistItemDto> known = await GetKnownMoviesAsync(cancellationToken);
        IReadOnlyDictionary<int, MovieRatings> ratings = await GetRatingsAsync(
            movies.Where(movie => !known.Contains(movie.TmdbId)).ToArray(),
            cancellationToken);
        return movies
            .DistinctBy(movie => movie.TmdbId)
            .OrderByDescending(movie => HasTitle(movie, words))
            .Select(movie => known[movie.TmdbId].FirstOrDefault()
                ?? ToDto(
                    movie with { Ratings = ratings.GetValueOrDefault(movie.TmdbId, MovieRatings.None) },
                    "tmdb",
                    "tmdb"))
            .ToArray();
    }

    private async Task<IReadOnlyDictionary<int, MovieRatings>> GetRatingsAsync(
        IReadOnlyList<StreamingCatalogMovie> movies,
        CancellationToken cancellationToken)
    {
        IMovieRatingsSource? source = ratingsSources.FirstOrDefault(candidate => candidate.IsEnabled);
        return source is null || movies.Count == 0
            ? new Dictionary<int, MovieRatings>()
            : await source.GetAsync(
                movies
                    .Take(source.BatchSize)
                    .Select(movie => new MovieRatingsRequest(movie.TmdbId, movie.OriginalTitle ?? movie.Title, movie.Year))
                    .ToArray(),
                cancellationToken) ?? new Dictionary<int, MovieRatings>();
    }

    private async Task<ILookup<int, WatchlistItemDto>> GetKnownMoviesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<WatchlistItemDto> items = await queryService.GetItemsAsync(
            new WatchlistQuery(
                WatchlistCollection.Movie,
                new HashSet<AvailabilityStatus>
                {
                    AvailabilityStatus.AvailableOnPlex,
                    AvailabilityStatus.NotOnPlex,
                    AvailabilityStatus.Unreleased,
                    AvailabilityStatus.UnknownMatch
                },
                WatchlistSort.AddedDescending),
            cancellationToken);
        return items
            .Where(item => item.TmdbId is not null)
            .ToLookup(item => item.TmdbId!.Value);
    }

    private static string[] GetWords(string? text)
    {
        return text is null ? [] : Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether one of the movie's titles is exactly the searched text.</summary>
    private static bool HasTitle(StreamingCatalogMovie movie, string[] words)
    {
        return new[] { movie.Title, movie.LocalizedTitle, movie.OriginalTitle }
            .Any(title => GetWords(title).SequenceEqual(words));
    }

    private static bool MatchesEveryWord(StreamingCatalogMovie movie, string[] words)
    {
        string text = Normalize($"{movie.Title} {movie.LocalizedTitle} {movie.OriginalTitle} {movie.Year}");
        return words.Length > 0 && words.All(word => text.Contains(word, StringComparison.Ordinal));
    }

    private static string Normalize(string value)
    {
        StringBuilder text = new();
        foreach (char character in value.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(character))
            {
                char lower = char.ToLowerInvariant(character);
                text.Append(lower == '\u0142' ? 'l' : lower);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                text.Append(' ');
            }
        }

        return text.ToString();
    }

    private static WatchlistItemDto ToDto(StreamingCatalogMovie movie, string idPrefix, string source)
    {
        string tmdbId = movie.TmdbId.ToString(CultureInfo.InvariantCulture);
        return new WatchlistItemDto(
            $"{idPrefix}-movie-{tmdbId}",
            "movie",
            source,
            tmdbId,
            movie.Title,
            movie.Year,
            movie.Overview,
            movie.PosterUrl,
            movie.BackdropUrl,
            "released",
            "not_on_plex",
            NotOnWatchlist,
            true,
            true,
            [],
            movie.Links.Select(link => link.ProviderName).ToArray(),
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch)
        {
            TmdbId = movie.TmdbId,
            Genres = movie.Genres,
            RuntimeMinutes = movie.RuntimeMinutes,
            Ratings = movie.Ratings,
            StreamingLinks = movie.Links.Select(StreamingLinkDto.FromDomain).ToArray()
        };
    }
}
