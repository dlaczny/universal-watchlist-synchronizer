using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>
/// Reads complete authenticated TV source state from Trakt, resuming only explicit rate-limited reads.
/// </summary>
public sealed class TraktTvClient(
    IHttpClientFactory httpClientFactory,
    IOptions<TraktOptions> options,
    TimeProvider? timeProvider = null) : ITraktTvClient, ITraktProgressClient, ITraktHistoryClient,
    ITraktMovieHistoryClient, ITraktShowImportClient, ITraktPersonalListClient,
    ITraktMovieMirrorClient, ITraktRawClient
{
    public const string HttpClientName = "TraktTv";

    internal const int MaximumPageSize = 100;

    private const string UserAgent = "WatchlistApp/1.0 (+https://github.com/dlaczny/universal-watchlist-synchronizer)";

    // At the supported page size this still permits a complete 100,000-row source catalog.
    private const int MaximumPageCount = 1_000;

    // Bound a single full read while still allowing a large catalog to resume after Trakt's cooldown.
    private const int MaximumRateLimitRetries = 6;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<TraktActivityCursor> GetLastActivitiesAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            "/sync/last_activities",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        ActivitiesResponse result = await ReadJsonAsync<ActivitiesResponse>(
            response,
            cancellationToken).ConfigureAwait(false);

        if (result.Shows?.WatchlistedAt is not DateTimeOffset showWatchlistedAt
            || result.Episodes?.WatchedAt is not DateTimeOffset episodeWatchedAt)
        {
            throw new TraktParseException();
        }

        return new TraktActivityCursor(
            showWatchlistedAt.ToUniversalTime(),
            episodeWatchedAt.ToUniversalTime());
    }

    public async Task<TraktPagedResult<TraktWatchlistShow>> GetWatchlistAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        using HttpClient httpClient = CreateHttpClient();
        return await ReadPaginatedAsync<WatchlistItemResponse, TraktWatchlistShow>(
            httpClient,
            accessToken,
            page => $"/sync/watchlist/shows/added/asc?page={page}&limit={pageSize}",
            MapWatchlistShow,
            item => item.Ids.TraktId,
            pageSize,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TraktPagedResult<TraktWatchedShowProgress>> GetWatchedProgressAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        using HttpClient httpClient = CreateHttpClient();
        return await ReadPaginatedAsync<WatchedProgressResponse, TraktWatchedShowProgress>(
            httpClient,
            accessToken,
            page => "/sync/progress/watched" +
                "?hide_completed=false" +
                "&hide_not_completed=false" +
                "&only_rewatching=false" +
                $"&page={page}" +
                $"&limit={pageSize}",
            MapWatchedProgress,
            item => item.Ids.TraktId,
            pageSize,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TraktDetailedShowProgress> GetDetailedProgressAsync(
        string accessToken,
        long traktId,
        CancellationToken cancellationToken)
    {
        EnsurePositiveTraktId(traktId);
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            $"/shows/{traktId}/progress/watched?hidden=false&specials=false&count_specials=false",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        DetailedProgressResponse result = await ReadJsonAsync<DetailedProgressResponse>(
            response,
            cancellationToken).ConfigureAwait(false);
        ValidateTotals(result.Aired, result.Completed);
        if (result.Seasons is null)
        {
            throw new TraktParseException();
        }

        HashSet<int> seasonNumbers = [];
        List<TraktDetailedSeasonProgress> seasons = [];
        foreach (DetailedSeasonResponse? sourceSeason in result.Seasons)
        {
            if (sourceSeason is null
                || sourceSeason.Number is not int seasonNumber
                || seasonNumber <= 0
                || !seasonNumbers.Add(seasonNumber))
            {
                throw new TraktParseException();
            }

            ValidateTotals(sourceSeason.Aired, sourceSeason.Completed);
            if (sourceSeason.Episodes is null)
            {
                throw new TraktParseException();
            }

            HashSet<int> episodeNumbers = [];
            List<TraktDetailedEpisodeProgress> episodes = [];
            foreach (DetailedEpisodeResponse? sourceEpisode in sourceSeason.Episodes)
            {
                if (sourceEpisode is null
                    || sourceEpisode.Number is not int episodeNumber
                    || episodeNumber <= 0
                    || sourceEpisode.Completed is not bool completed
                    || !episodeNumbers.Add(episodeNumber))
                {
                    throw new TraktParseException();
                }

                episodes.Add(new TraktDetailedEpisodeProgress(
                    seasonNumber,
                    episodeNumber,
                    completed,
                    sourceEpisode.LastWatchedAt?.ToUniversalTime()));
            }

            seasons.Add(new TraktDetailedSeasonProgress(
                seasonNumber,
                sourceSeason.Aired!.Value,
                sourceSeason.Completed!.Value,
                episodes.OrderBy(episode => episode.EpisodeNumber).ToArray()));
        }

        return new TraktDetailedShowProgress(
            result.Aired!.Value,
            result.Completed!.Value,
            seasons.OrderBy(season => season.SeasonNumber).ToArray());
    }

    public async Task<TraktShowMetadata> GetShowMetadataAsync(
        string accessToken,
        long traktId,
        CancellationToken cancellationToken)
    {
        EnsurePositiveTraktId(traktId);
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            $"/shows/{traktId}?extended=full",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        ShowResponse result = await ReadJsonAsync<ShowResponse>(
            response,
            cancellationToken).ConfigureAwait(false);
        TraktShowIds ids = MapShowIds(result.Ids);
        if (ids.TraktId != traktId)
        {
            throw new TraktParseException();
        }

        return new TraktShowMetadata(
            ids,
            NormalizeRequired(result.Title),
            ValidateYear(result.Year),
            NormalizeOptional(result.Overview),
            result.Status);
    }

    public async Task<IReadOnlyList<TraktSeasonEpisode>> GetSeasonAsync(
        string accessToken,
        long traktId,
        int seasonNumber,
        CancellationToken cancellationToken)
    {
        EnsurePositiveTraktId(traktId);
        if (seasonNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seasonNumber));
        }

        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            $"/shows/{traktId}/seasons/{seasonNumber}?extended=full",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        IReadOnlyList<EpisodeResponse?> result = await ReadJsonAsync<List<EpisodeResponse?>>(
            response,
            cancellationToken).ConfigureAwait(false);

        HashSet<int> episodeNumbers = [];
        HashSet<long> traktEpisodeIds = [];
        List<TraktSeasonEpisode> episodes = [];
        foreach (EpisodeResponse? sourceEpisode in result)
        {
            if (sourceEpisode is null)
            {
                throw new TraktParseException();
            }

            TraktSeasonEpisode episode = MapEpisode(sourceEpisode);
            if (episode.SeasonNumber != seasonNumber
                || !episodeNumbers.Add(episode.EpisodeNumber)
                || !traktEpisodeIds.Add(episode.TraktEpisodeId))
            {
                throw new TraktParseException();
            }

            episodes.Add(episode);
        }

        TraktSeasonEpisode[] orderedEpisodes = episodes
            .OrderBy(episode => episode.EpisodeNumber)
            .ThenBy(episode => episode.TraktEpisodeId)
            .ToArray();
        return Array.AsReadOnly(orderedEpisodes);
    }

    public async Task<IReadOnlyList<TraktWatchedShow>> GetWatchedShowsAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        IReadOnlyList<WatchedShowResponse> shows = await ReadUntilEmptyAsync<WatchedShowResponse>(
            accessToken,
            page => $"/sync/watched/shows?extended=progress&page={page}&limit={pageSize}",
            show => MapShowIds(show.Show?.Ids).TraktId,
            cancellationToken).ConfigureAwait(false);
        return shows
            .Select(show => new TraktWatchedShow(
                MapShowIds(show.Show?.Ids),
                (show.Seasons ?? throw new TraktParseException())
                    .SelectMany(season => (season?.Episodes ?? throw new TraktParseException())
                        .Select(episode => MapWatchedEpisode(season.Number, episode)))
                    .ToArray()))
            .ToArray();
    }

    public async Task<IReadOnlyDictionary<int, DateTimeOffset>> GetWatchedMoviesAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        IReadOnlyList<WatchedMovieResponse> movies = await ReadUntilEmptyAsync<WatchedMovieResponse>(
            accessToken,
            page => $"/sync/watched/movies?page={page}&limit={pageSize}",
            movie => MapShowIds(movie.Movie?.Ids).TraktId,
            cancellationToken).ConfigureAwait(false);
        return movies
            .Where(movie => movie.Movie!.Ids!.Tmdb is not null)
            .GroupBy(movie => movie.Movie!.Ids!.Tmdb!.Value)
            .ToDictionary(
                group => group.Key,
                // A movie that was watched on an unknown day has no date.
                group => group.Max(movie => movie.LastWatchedAt ?? DateTimeOffset.UnixEpoch).ToUniversalTime());
    }

    public async Task<IReadOnlyList<PastMoviePlay>> GetMoviePlaysAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        IReadOnlyList<MoviePlayResponse> plays = await ReadUntilEmptyAsync<MoviePlayResponse>(
            accessToken,
            page => $"/sync/history/movies?page={page}&limit={pageSize}",
            play => play.Id ?? throw new TraktParseException(),
            cancellationToken).ConfigureAwait(false);
        return plays
            .Where(play => play.Movie?.Ids?.Tmdb is not null)
            .Select(play => new PastMoviePlay(
                play.Movie!.Ids!.Tmdb!.Value,
                // Trakt marks an unknown day with the first moments of 1970.
                play.WatchedAt?.UtcDateTime.Year > 1970 ? play.WatchedAt.Value.ToUniversalTime() : null))
            .ToArray();
    }

    public async Task<IReadOnlyList<int>> AddMoviesAsync(
        string accessToken,
        IReadOnlyList<PastMoviePlay> plays,
        CancellationToken cancellationToken)
    {
        object body = new
        {
            movies = plays.Select(play => new
            {
                watched_at = play.WatchedAt?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                    ?? "unknown",
                ids = new { tmdb = play.TmdbId }
            })
        };
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            "/sync/history",
            accessToken,
            cancellationToken,
            body).ConfigureAwait(false);
        EnsureSuccess(response);
        HistoryChangeResponse result = await ReadJsonAsync<HistoryChangeResponse>(
            response,
            cancellationToken).ConfigureAwait(false);
        int[] unknown = (result.NotFound?.Movies ?? []).Select(movie => movie?.Ids?.Tmdb).OfType<int>().ToArray();
        return result.Added?.Movies + unknown.Length == plays.Count ? unknown : throw new TraktParseException();
    }

    public async Task<bool> AddMovieAsync(string accessToken, MoviePlay play, CancellationToken cancellationToken)
    {
        object body = new
        {
            movies = new[] { new { watched_at = play.WatchedAt.UtcDateTime, ids = new { tmdb = play.TmdbId } } }
        };
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            "/sync/history",
            accessToken,
            cancellationToken,
            body).ConfigureAwait(false);
        EnsureSuccess(response);
        HistoryChangeResponse result = await ReadJsonAsync<HistoryChangeResponse>(
            response,
            cancellationToken).ConfigureAwait(false);
        return (result.Added?.Movies ?? throw new TraktParseException()) > 0;
    }

    public async Task<IReadOnlyList<TraktUpNextShow>> GetUpNextAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        IReadOnlyList<UpNextResponse> shows = await ReadUntilEmptyAsync<UpNextResponse>(
            accessToken,
            page => $"/sync/progress/up_next?page={page}&limit={pageSize}",
            show => MapShowIds(show.Show?.Ids).TraktId,
            cancellationToken).ConfigureAwait(false);
        return shows
            .Where(show => show.Progress?.NextEpisode is not null)
            .Select(show =>
            {
                EpisodeResponse episode = show.Progress!.NextEpisode!;
                TraktSeasonEpisode mapped = MapEpisode(episode);
                return new TraktUpNextShow(
                    MapShowIds(show.Show?.Ids),
                    mapped.SeasonNumber,
                    mapped.EpisodeNumber,
                    episode.Ids?.Tmdb is int tmdbId and > 0 ? tmdbId : null);
            })
            .ToArray();
    }

    public async Task<TraktShowSchedule?> FindShowAsync(
        string accessToken,
        int tmdbId,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage search = await SendAsync(
            httpClient,
            $"/search/tmdb/{tmdbId}?type=show",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(search);
        IReadOnlyList<SearchResponse?> found = await ReadJsonAsync<List<SearchResponse?>>(
            search,
            cancellationToken).ConfigureAwait(false);
        ShowResponse? show = found.Select(item => item?.Show).FirstOrDefault(item => item?.Ids?.Tmdb == tmdbId);
        if (show is null)
        {
            return null;
        }

        long traktId = MapShowIds(show.Ids).TraktId;
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            $"/shows/{traktId}/seasons?extended=full,episodes",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        IReadOnlyList<SeasonResponse?> seasons = await ReadJsonAsync<List<SeasonResponse?>>(
            response,
            cancellationToken).ConfigureAwait(false);
        return new TraktShowSchedule(
            traktId,
            show.Title,
            seasons
                .SelectMany(season => season?.Episodes ?? [])
                .Select(episode => MapEpisode(episode ?? throw new TraktParseException()))
                .ToArray());
    }

    public async Task<IReadOnlySet<long>> GetDroppedShowsAsync(string accessToken, CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        IReadOnlyList<SearchResponse> shows = await ReadUntilEmptyAsync<SearchResponse>(
            accessToken,
            page => $"/users/hidden/dropped?type=show&page={page}&limit={pageSize}",
            item => MapShowIds(item.Show?.Ids).TraktId,
            cancellationToken).ConfigureAwait(false);
        return shows.Select(item => MapShowIds(item.Show?.Ids).TraktId).ToHashSet();
    }

    public async Task DropShowsAsync(
        string accessToken,
        IReadOnlyCollection<long> traktIds,
        CancellationToken cancellationToken)
    {
        object body = new { shows = traktIds.Select(id => new { ids = new { trakt = id } }) };
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            "/users/hidden/dropped",
            accessToken,
            cancellationToken,
            body).ConfigureAwait(false);
        EnsureSuccess(response);
    }

    public async Task<IReadOnlyList<TraktPersonalList>> GetListsAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            "/users/me/lists",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        IReadOnlyList<ListResponse?> lists = await ReadJsonAsync<List<ListResponse?>>(
            response,
            cancellationToken).ConfigureAwait(false);
        return lists
            .Select(list => new TraktPersonalList(
                list?.Ids?.Trakt ?? throw new TraktParseException(),
                NormalizeRequired(list.Name)))
            .ToArray();
    }

    public async Task<PersonalListResult> AddToListAsync(
        string accessToken,
        long listId,
        PersonalListItems items,
        CancellationToken cancellationToken)
    {
        object body = new
        {
            shows = items.Shows.Select(show => show.Season is int season
                ? (object)new { ids = new { tmdb = show.TmdbId }, seasons = new[] { new { number = season } } }
                : new { ids = new { tmdb = show.TmdbId } }),
            movies = items.Movies.Select(id => new { ids = new { tmdb = id } })
        };
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            $"/users/me/lists/{listId}/items",
            accessToken,
            cancellationToken,
            body).ConfigureAwait(false);
        EnsureSuccess(response);
        ListChangeResponse result = await ReadJsonAsync<ListChangeResponse>(
            response,
            cancellationToken).ConfigureAwait(false);
        return new PersonalListResult(
            result.Added?.Total ?? throw new TraktParseException(),
            result.Existing?.Total ?? 0,
            (result.NotFound?.Shows ?? []).Select(show => show?.Ids?.Tmdb)
                .Concat((result.NotFound?.Movies ?? []).Select(movie => movie?.Ids?.Tmdb))
                .OfType<int>()
                .ToArray());
    }

    public async Task<TraktLimits> GetLimitsAsync(string accessToken, CancellationToken cancellationToken)
    {
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            "/users/settings",
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        SettingsResponse settings = await ReadJsonAsync<SettingsResponse>(
            response,
            cancellationToken).ConfigureAwait(false);
        return new TraktLimits(
            settings.User?.Vip == true,
            settings.Limits?.Watchlist?.ItemCount,
            settings.Limits?.List?.Count,
            settings.Limits?.List?.ItemCount);
    }

    public Task<IReadOnlyList<TraktMovie>> GetWatchedMovieTitlesAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        return GetMoviesAsync("/sync/watched/movies", accessToken, cancellationToken);
    }

    public Task<IReadOnlyList<TraktMovie>> GetWatchlistMoviesAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        return GetMoviesAsync("/sync/watchlist/movies/added/asc", accessToken, cancellationToken);
    }

    public async Task<IReadOnlyList<RatedTraktMovie>> GetMovieRatingsAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        return (await ReadMoviesAsync("/sync/ratings/movies", accessToken, cancellationToken).ConfigureAwait(false))
            .Where(item => item.Movie!.Ids!.Tmdb is not null)
            .Select(item => new RatedTraktMovie(
                item.Movie!.Ids!.Tmdb!.Value,
                item.Movie.Title ?? string.Empty,
                item.Rating ?? throw new TraktParseException()))
            .ToArray();
    }

    /// <summary>TMDB IDs of series that were rated as a whole.</summary>
    public async Task<IReadOnlySet<int>> GetRatedShowsAsync(string accessToken, CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        return (await ReadUntilEmptyAsync<SearchResponse>(
            accessToken,
            page => $"/sync/ratings/shows?page={page}&limit={pageSize}",
            item => MapShowIds(item.Show?.Ids).TraktId,
            cancellationToken).ConfigureAwait(false))
            .Select(item => item.Show!.Ids!.Tmdb)
            .OfType<int>()
            .ToHashSet();
    }

    public async Task<IReadOnlySet<(int ShowTmdbId, int SeasonNumber)>> GetRatedSeasonsAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        return (await ReadUntilEmptyAsync<RatedSeasonResponse>(
            accessToken,
            page => $"/sync/ratings/seasons?page={page}&limit={pageSize}",
            // Seasons do not always come with a Trakt ID.
            item => (MapShowIds(item.Show?.Ids).TraktId * 10_000) + (item.Season?.Number ?? throw new TraktParseException()),
            cancellationToken).ConfigureAwait(false))
            .Where(item => item.Show?.Ids?.Tmdb is not null)
            .Select(item => (item.Show!.Ids!.Tmdb!.Value, item.Season!.Number!.Value))
            .ToHashSet();
    }

    public async Task<int> CountOtherWatchlistItemsAsync(string accessToken, CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        int count = 0;
        foreach (string type in new[] { "shows", "seasons", "episodes" })
        {
            count += (await ReadUntilEmptyAsync<WatchlistEntryResponse>(
                accessToken,
                page => $"/sync/watchlist/{type}/added/asc?page={page}&limit={pageSize}",
                item => item.Id ?? throw new TraktParseException(),
                cancellationToken).ConfigureAwait(false)).Count;
        }

        return count;
    }

    public async Task<IReadOnlyList<int>> RateMoviesAsync(
        string accessToken,
        IReadOnlyList<MovieRating> ratings,
        CancellationToken cancellationToken)
    {
        MovieChangeResponse result = await ChangeMoviesAsync(
            "/sync/ratings",
            accessToken,
            ratings.Select(rating => (object)new
            {
                rating = rating.Rating,
                rated_at = (rating.RatedAt ?? _timeProvider.GetUtcNow()).UtcDateTime
                    .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ids = new { tmdb = rating.TmdbId }
            }),
            cancellationToken).ConfigureAwait(false);
        return (result.NotFound?.Movies ?? []).Select(movie => movie?.Ids?.Tmdb).OfType<int>().ToArray();
    }

    public Task AddToWatchlistAsync(
        string accessToken,
        IReadOnlyList<int> tmdbIds,
        CancellationToken cancellationToken)
    {
        return ChangeMoviesAsync("/sync/watchlist", accessToken, ToIds(tmdbIds), cancellationToken);
    }

    public Task RemoveFromWatchlistAsync(
        string accessToken,
        IReadOnlyList<int> tmdbIds,
        CancellationToken cancellationToken)
    {
        return ChangeMoviesAsync("/sync/watchlist/remove", accessToken, ToIds(tmdbIds), cancellationToken);
    }

    private static IEnumerable<object> ToIds(IEnumerable<int> tmdbIds)
    {
        return tmdbIds.Select(id => (object)new { ids = new { tmdb = id } });
    }

    private async Task<MovieChangeResponse> ChangeMoviesAsync(
        string path,
        string accessToken,
        IEnumerable<object> movies,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            path,
            accessToken,
            cancellationToken,
            new { movies }).ConfigureAwait(false);
        EnsureSuccess(response);
        return await ReadJsonAsync<MovieChangeResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<TraktMovie>> GetMoviesAsync(
        string path,
        string accessToken,
        CancellationToken cancellationToken)
    {
        return (await ReadMoviesAsync(path, accessToken, cancellationToken).ConfigureAwait(false))
            .Where(item => item.Movie!.Ids!.Tmdb is not null)
            .Select(item => new TraktMovie(item.Movie!.Ids!.Tmdb!.Value, item.Movie.Title ?? string.Empty))
            .ToArray();
    }

    private Task<IReadOnlyList<MovieItemResponse>> ReadMoviesAsync(
        string path,
        string accessToken,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        return ReadUntilEmptyAsync<MovieItemResponse>(
            accessToken,
            page => $"{path}?page={page}&limit={pageSize}",
            item => MapShowIds(item.Movie?.Ids).TraktId,
            cancellationToken);
    }

    public Task AddEpisodesAsync(
        string accessToken,
        IReadOnlyDictionary<LibraryEpisode, DateTimeOffset> episodes,
        CancellationToken cancellationToken)
    {
        return ChangeHistoryAsync(
            "/sync/history",
            accessToken,
            episodes.Keys,
            episode => new { number = episode.EpisodeNumber, watched_at = episodes[episode].UtcDateTime },
            cancellationToken);
    }

    public Task RemoveEpisodesAsync(
        string accessToken,
        IReadOnlyCollection<LibraryEpisode> episodes,
        CancellationToken cancellationToken)
    {
        return ChangeHistoryAsync(
            "/sync/history/remove",
            accessToken,
            episodes,
            episode => new { number = episode.EpisodeNumber },
            cancellationToken);
    }

    private async Task ChangeHistoryAsync(
        string path,
        string accessToken,
        IEnumerable<LibraryEpisode> episodes,
        Func<LibraryEpisode, object> toItem,
        CancellationToken cancellationToken)
    {
        object body = new
        {
            shows = episodes.GroupBy(episode => episode.SeriesTmdbId).Select(show => new
            {
                ids = new { tmdb = show.Key },
                seasons = show.GroupBy(episode => episode.SeasonNumber).Select(season => new
                {
                    number = season.Key,
                    episodes = season.Select(toItem)
                })
            })
        };
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            path,
            accessToken,
            cancellationToken,
            body).ConfigureAwait(false);
        EnsureSuccess(response);
    }

    async Task<JsonElement> ITraktRawClient.GetAsync(
        string accessToken,
        string path,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = CreateHttpClient();
        using HttpResponseMessage response = await SendAsync(
            httpClient,
            path,
            accessToken,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        if (response.Headers.TryGetValues("X-Pagination-Page-Count", out IEnumerable<string>? pages)
            && int.TryParse(pages.FirstOrDefault(), out int pageCount)
            && pageCount > 1)
        {
            // Only the first page would be returned.
            throw new TraktParseException();
        }

        return await ReadJsonAsync<JsonElement>(response, cancellationToken).ConfigureAwait(false);
    }

    async Task<IReadOnlyList<JsonElement>> ITraktRawClient.GetAllAsync(
        string accessToken,
        string path,
        CancellationToken cancellationToken)
    {
        int pageSize = GetPageSize();
        char separator = path.Contains('?') ? '&' : '?';
        using HttpClient httpClient = CreateHttpClient();
        HashSet<string> known = new(StringComparer.Ordinal);
        List<JsonElement> results = [];
        for (int page = 1; page <= MaximumPageCount; page++)
        {
            using HttpResponseMessage response = await SendAsync(
                httpClient,
                $"{path}{separator}page={page}&limit={pageSize}",
                accessToken,
                cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response);
            IReadOnlyList<JsonElement> items = await ReadJsonAsync<List<JsonElement>>(
                response,
                cancellationToken).ConfigureAwait(false);
            if (items.Count == 0)
            {
                return results;
            }

            foreach (JsonElement item in items)
            {
                if (item.ValueKind != JsonValueKind.Object || !known.Add(item.GetRawText()))
                {
                    throw new TraktParseException();
                }

                results.Add(item);
            }
        }

        throw new TraktParseException();
    }

    /// <summary>Trakt sends placeholder page counts here, so only an empty page ends the list.</summary>
    private async Task<IReadOnlyList<TResponse>> ReadUntilEmptyAsync<TResponse>(
        string accessToken,
        Func<int, string> requestPath,
        Func<TResponse, long> identity,
        CancellationToken cancellationToken)
        where TResponse : class
    {
        using HttpClient httpClient = CreateHttpClient();
        HashSet<long> identities = [];
        List<TResponse> results = [];
        for (int page = 1; page <= MaximumPageCount; page++)
        {
            using HttpResponseMessage response = await SendAsync(
                httpClient,
                requestPath(page),
                accessToken,
                cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response);
            IReadOnlyList<TResponse?> items = await ReadJsonAsync<List<TResponse?>>(
                response,
                cancellationToken).ConfigureAwait(false);
            if (items.Count == 0)
            {
                return results;
            }

            foreach (TResponse? item in items)
            {
                if (item is null || !identities.Add(identity(item)))
                {
                    throw new TraktParseException();
                }

                results.Add(item);
            }
        }

        throw new TraktParseException();
    }

    private static TraktWatchedEpisode MapWatchedEpisode(int? seasonNumber, WatchedEpisodeResponse? episode)
    {
        return seasonNumber is >= 0 && episode is { Number: > 0, LastWatchedAt: not null }
            ? new TraktWatchedEpisode(
                seasonNumber.Value,
                episode.Number.Value,
                episode.LastWatchedAt.Value.ToUniversalTime())
            : throw new TraktParseException();
    }

    private async Task<TraktPagedResult<TOutput>> ReadPaginatedAsync<TResponse, TOutput>(
        HttpClient httpClient,
        string accessToken,
        Func<int, string> requestPath,
        Func<TResponse, TOutput> map,
        Func<TOutput, long> identity,
        int pageSize,
        CancellationToken cancellationToken)
        where TResponse : class
    {
        List<TOutput> results = [];
        HashSet<long> identities = [];
        int page = 1;
        int? expectedPageCount = null;

        while (expectedPageCount is null || page <= expectedPageCount.Value)
        {
            using HttpResponseMessage response = await SendAsync(
                httpClient,
                requestPath(page),
                accessToken,
                cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response);
            IReadOnlyList<TResponse?> pageItems = await ReadJsonAsync<List<TResponse?>>(
                response,
                cancellationToken).ConfigureAwait(false);
            int pageCount = ReadPageCount(response, pageItems.Count, page, expectedPageCount);
            if (expectedPageCount is null)
            {
                expectedPageCount = pageCount;
            }
            else if (expectedPageCount.Value != pageCount)
            {
                throw new TraktParseException();
            }

            foreach (TResponse? pageItem in pageItems)
            {
                if (pageItem is null)
                {
                    throw new TraktParseException();
                }

                TOutput mapped = map(pageItem);
                long mappedIdentity = identity(mapped);
                if (mappedIdentity <= 0 || !identities.Add(mappedIdentity))
                {
                    throw new TraktParseException();
                }

                results.Add(mapped);
            }

            try
            {
                page = checked(page + 1);
            }
            catch (OverflowException)
            {
                throw new TraktParseException();
            }
        }

        TOutput[] orderedResults = results.OrderBy(identity).ToArray();
        return new TraktPagedResult<TOutput>(
            expectedPageCount ?? 1,
            pageSize,
            orderedResults);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpClient httpClient,
        string requestPath,
        string accessToken,
        CancellationToken cancellationToken,
        object? body = null)
    {
        string normalizedAccessToken = NormalizeCredential(accessToken);
        string clientId = NormalizeCredential(options.Value.ClientId);
        for (int retryCount = 0; ; retryCount++)
        {
            using HttpRequestMessage request = new(body is null ? HttpMethod.Get : HttpMethod.Post, requestPath)
            {
                Content = body is null ? null : JsonContent.Create(body)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", normalizedAccessToken);
            request.Headers.TryAddWithoutValidation("trakt-api-version", "2");
            request.Headers.TryAddWithoutValidation("trakt-api-key", clientId);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

            HttpResponseMessage response;
            try
            {
                response = await httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseContentRead,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                throw new TraktUnavailableException();
            }
            catch (IOException)
            {
                throw new TraktUnavailableException();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TraktUnavailableException();
            }

            if (response.StatusCode != HttpStatusCode.TooManyRequests)
            {
                return response;
            }

            TimeSpan? retryAfter = ReadRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            if (retryAfter is null || retryCount >= MaximumRateLimitRetries)
            {
                throw new TraktRateLimitedException(retryAfter);
            }

            await Task.Delay(retryAfter.Value, _timeProvider, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<TResponse> ReadJsonAsync<TResponse>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(
                cancellationToken).ConfigureAwait(false);
            TResponse? result = await JsonSerializer.DeserializeAsync<TResponse>(
                stream,
                SerializerOptions,
                cancellationToken).ConfigureAwait(false);
            return result ?? throw new TraktParseException();
        }
        catch (JsonException)
        {
            throw new TraktParseException();
        }
        catch (NotSupportedException)
        {
            throw new TraktParseException();
        }
        catch (HttpRequestException)
        {
            throw new TraktUnavailableException();
        }
        catch (IOException)
        {
            throw new TraktUnavailableException();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TraktUnavailableException();
        }
    }

    private void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new TraktRateLimitedException(ReadRetryAfter(response.Headers.RetryAfter));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new TraktUnavailableException();
        }
    }

    private TimeSpan? ReadRetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is TimeSpan delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter?.Date is not DateTimeOffset date)
        {
            return null;
        }

        TimeSpan delay = date - _timeProvider.GetUtcNow();
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private static int ReadPageCount(
        HttpResponseMessage response,
        int itemCount,
        int page,
        int? expectedPageCount)
    {
        if (!response.Headers.TryGetValues("X-Pagination-Page-Count", out IEnumerable<string>? values))
        {
            if (itemCount == 0 && page == 1 && expectedPageCount is null)
            {
                return 1;
            }

            throw new TraktParseException();
        }

        string[] pageCountValues = values.ToArray();
        if (pageCountValues.Length != 1
            || !int.TryParse(
                pageCountValues[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int pageCount)
            || pageCount < 0
            || pageCount > MaximumPageCount
            || (itemCount > 0 && pageCount == 0))
        {
            throw new TraktParseException();
        }

        return pageCount == 0 ? 1 : pageCount;
    }

    private static TraktWatchlistShow MapWatchlistShow(WatchlistItemResponse item)
    {
        if (item.Show is null || item.ListedAt is not DateTimeOffset listedAt)
        {
            throw new TraktParseException();
        }

        return new TraktWatchlistShow(
            MapShowIds(item.Show.Ids),
            NormalizeRequired(item.Show.Title),
            ValidateYear(item.Show.Year),
            listedAt.ToUniversalTime());
    }

    private static TraktWatchedShowProgress MapWatchedProgress(WatchedProgressResponse item)
    {
        if (item.Show is null || item.Progress is null)
        {
            throw new TraktParseException();
        }

        ValidateTotals(item.Progress.Aired, item.Progress.Completed);
        return new TraktWatchedShowProgress(
            MapShowIds(item.Show.Ids),
            NormalizeRequired(item.Show.Title),
            ValidateYear(item.Show.Year),
            item.Progress.Aired!.Value,
            item.Progress.Completed!.Value,
            item.Progress.NextEpisode is null ? null : MapProgressEpisode(item.Progress.NextEpisode),
            item.Progress.LastEpisode is null ? null : MapProgressEpisode(item.Progress.LastEpisode));
    }

    private static TraktShowIds MapShowIds(ShowIdsResponse? ids)
    {
        if (ids?.Trakt is not long traktId || traktId <= 0)
        {
            throw new TraktParseException();
        }

        ValidateOptionalPositive(ids.Tvdb);
        ValidateOptionalPositive(ids.Tmdb);
        return new TraktShowIds(
            traktId,
            ids.Tvdb,
            ids.Tmdb,
            NormalizeOptional(ids.Imdb)?.ToLowerInvariant());
    }

    private static TraktSeasonEpisode MapEpisode(EpisodeResponse episode)
    {
        if (episode.Season is not int seasonNumber
            || seasonNumber < 0
            || episode.Number is not int episodeNumber
            || episodeNumber <= 0
            || episode.Ids?.Trakt is not long traktEpisodeId
            || traktEpisodeId <= 0)
        {
            throw new TraktParseException();
        }

        int? tvdbId = episode.Ids.Tvdb switch
        {
            null or 0 => null,
            > 0 => episode.Ids.Tvdb,
            _ => throw new TraktParseException()
        };
        return new TraktSeasonEpisode(
            traktEpisodeId,
            tvdbId,
            seasonNumber,
            episodeNumber,
            NormalizeOptional(episode.Title),
            episode.FirstAired?.ToUniversalTime());
    }

    private static TraktSeasonEpisode MapProgressEpisode(EpisodeResponse episode)
    {
        TraktSeasonEpisode mapped = MapEpisode(episode);
        if (mapped.SeasonNumber == 0)
        {
            throw new TraktParseException();
        }

        return mapped;
    }

    private static void ValidateTotals(int? aired, int? completed)
    {
        if (aired is not int airedValue
            || completed is not int completedValue
            || airedValue < 0
            || completedValue < 0
            || completedValue > airedValue)
        {
            throw new TraktParseException();
        }
    }

    private static void ValidateOptionalPositive(int? value)
    {
        if (value is <= 0)
        {
            throw new TraktParseException();
        }
    }

    private static int? ValidateYear(int? year)
    {
        if (year is <= 0)
        {
            throw new TraktParseException();
        }

        return year;
    }

    private static string NormalizeRequired(string? value)
    {
        return NormalizeOptional(value) ?? throw new TraktParseException();
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string NormalizeCredential(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new TraktUnavailableException();
        }

        return value.Trim();
    }

    private static void EnsurePositiveTraktId(long traktId)
    {
        if (traktId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(traktId));
        }
    }

    private HttpClient CreateHttpClient()
    {
        return httpClientFactory.CreateClient(HttpClientName);
    }

    private int GetPageSize()
    {
        int pageSize = options.Value.PageSize;
        if (pageSize is < 1 or > MaximumPageSize)
        {
            throw new TraktUnavailableException();
        }

        return pageSize;
    }

    private sealed record ActivitiesResponse(
        [property: JsonPropertyName("episodes")] EpisodeActivitiesResponse? Episodes,
        [property: JsonPropertyName("shows")] ShowActivitiesResponse? Shows);

    private sealed record EpisodeActivitiesResponse(
        [property: JsonPropertyName("watched_at")] DateTimeOffset? WatchedAt);

    private sealed record ShowActivitiesResponse(
        [property: JsonPropertyName("watchlisted_at")] DateTimeOffset? WatchlistedAt);

    private sealed record WatchlistItemResponse(
        [property: JsonPropertyName("listed_at")] DateTimeOffset? ListedAt,
        [property: JsonPropertyName("show")] ShowResponse? Show);

    private sealed record WatchedProgressResponse(
        [property: JsonPropertyName("show")] ShowResponse? Show,
        [property: JsonPropertyName("progress")] ProgressResponse? Progress);

    private sealed record ProgressResponse(
        [property: JsonPropertyName("aired")] int? Aired,
        [property: JsonPropertyName("completed")] int? Completed,
        [property: JsonPropertyName("next_episode"), JsonRequired] EpisodeResponse? NextEpisode,
        [property: JsonPropertyName("last_episode"), JsonRequired] EpisodeResponse? LastEpisode);

    private sealed record DetailedProgressResponse(
        [property: JsonPropertyName("aired")] int? Aired,
        [property: JsonPropertyName("completed")] int? Completed,
        [property: JsonPropertyName("seasons")] IReadOnlyList<DetailedSeasonResponse?>? Seasons);

    private sealed record DetailedSeasonResponse(
        [property: JsonPropertyName("number")] int? Number,
        [property: JsonPropertyName("aired")] int? Aired,
        [property: JsonPropertyName("completed")] int? Completed,
        [property: JsonPropertyName("episodes")] IReadOnlyList<DetailedEpisodeResponse?>? Episodes);

    private sealed record DetailedEpisodeResponse(
        [property: JsonPropertyName("number")] int? Number,
        [property: JsonPropertyName("completed")] bool? Completed,
        [property: JsonPropertyName("last_watched_at")] DateTimeOffset? LastWatchedAt);

    private sealed record ShowResponse(
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("year")] int? Year,
        [property: JsonPropertyName("overview")] string? Overview,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("ids")] ShowIdsResponse? Ids);

    private sealed record ShowIdsResponse(
        [property: JsonPropertyName("trakt")] long? Trakt,
        [property: JsonPropertyName("tvdb")] int? Tvdb,
        [property: JsonPropertyName("tmdb")] int? Tmdb,
        [property: JsonPropertyName("imdb")] string? Imdb);

    private sealed record ListResponse(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("ids")] ShowIdsResponse? Ids);

    private sealed record ListChangeResponse(
        [property: JsonPropertyName("added")] ListCountsResponse? Added,
        [property: JsonPropertyName("existing")] ListCountsResponse? Existing,
        [property: JsonPropertyName("not_found")] ListNotFoundResponse? NotFound);

    private sealed record ListCountsResponse(
        [property: JsonPropertyName("movies")] int Movies,
        [property: JsonPropertyName("shows")] int Shows,
        [property: JsonPropertyName("seasons")] int Seasons)
    {
        public int Total => Movies + Shows + Seasons;
    }

    private sealed record ListNotFoundResponse(
        [property: JsonPropertyName("movies")] IReadOnlyList<MovieResponse?>? Movies,
        [property: JsonPropertyName("shows")] IReadOnlyList<MovieResponse?>? Shows);

    private sealed record SearchResponse(
        [property: JsonPropertyName("show")] ShowResponse? Show);

    private sealed record RatedSeasonResponse(
        [property: JsonPropertyName("season")] SeasonNumberResponse? Season,
        [property: JsonPropertyName("show")] ShowResponse? Show);

    private sealed record SeasonNumberResponse(
        [property: JsonPropertyName("number")] int? Number);

    private sealed record SeasonResponse(
        [property: JsonPropertyName("episodes")] IReadOnlyList<EpisodeResponse?>? Episodes);

    private sealed record EpisodeResponse(
        [property: JsonPropertyName("season")] int? Season,
        [property: JsonPropertyName("number")] int? Number,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("first_aired")] DateTimeOffset? FirstAired,
        [property: JsonPropertyName("ids")] EpisodeIdsResponse? Ids);

    private sealed record EpisodeIdsResponse(
        [property: JsonPropertyName("trakt")] long? Trakt,
        [property: JsonPropertyName("tvdb")] int? Tvdb,
        [property: JsonPropertyName("tmdb")] int? Tmdb = null);

    private sealed record HistoryChangeResponse(
        [property: JsonPropertyName("added")] HistoryCountsResponse? Added,
        [property: JsonPropertyName("not_found")] HistoryNotFoundResponse? NotFound);

    private sealed record HistoryNotFoundResponse(
        [property: JsonPropertyName("movies")] IReadOnlyList<MovieResponse?>? Movies);

    private sealed record MoviePlayResponse(
        [property: JsonPropertyName("id")] long? Id,
        [property: JsonPropertyName("watched_at")] DateTimeOffset? WatchedAt,
        [property: JsonPropertyName("movie")] MovieResponse? Movie);

    private sealed record HistoryCountsResponse(
        [property: JsonPropertyName("movies")] int? Movies);

    private sealed record WatchedMovieResponse(
        [property: JsonPropertyName("last_watched_at")] DateTimeOffset? LastWatchedAt,
        [property: JsonPropertyName("movie")] MovieResponse? Movie);

    private sealed record MovieItemResponse(
        [property: JsonPropertyName("rating")] int? Rating,
        [property: JsonPropertyName("movie")] TitledMovieResponse? Movie);

    private sealed record TitledMovieResponse(
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("ids")] ShowIdsResponse? Ids);

    private sealed record WatchlistEntryResponse(
        [property: JsonPropertyName("id")] long? Id);

    private sealed record MovieChangeResponse(
        [property: JsonPropertyName("not_found")] HistoryNotFoundResponse? NotFound);

    private sealed record SettingsResponse(
        [property: JsonPropertyName("user")] SettingsUserResponse? User,
        [property: JsonPropertyName("limits")] LimitsResponse? Limits);

    private sealed record SettingsUserResponse(
        [property: JsonPropertyName("vip")] bool? Vip);

    private sealed record LimitsResponse(
        [property: JsonPropertyName("list")] LimitResponse? List,
        [property: JsonPropertyName("watchlist")] LimitResponse? Watchlist);

    private sealed record LimitResponse(
        [property: JsonPropertyName("count")] int? Count,
        [property: JsonPropertyName("item_count")] int? ItemCount);

    private sealed record MovieResponse(
        [property: JsonPropertyName("ids")] ShowIdsResponse? Ids);

    private sealed record WatchedShowResponse(
        [property: JsonPropertyName("show")] ShowResponse? Show,
        [property: JsonPropertyName("seasons")] IReadOnlyList<WatchedSeasonResponse?>? Seasons);

    private sealed record WatchedSeasonResponse(
        [property: JsonPropertyName("number")] int? Number,
        [property: JsonPropertyName("episodes")] IReadOnlyList<WatchedEpisodeResponse?>? Episodes);

    private sealed record WatchedEpisodeResponse(
        [property: JsonPropertyName("number")] int? Number,
        [property: JsonPropertyName("last_watched_at")] DateTimeOffset? LastWatchedAt);

    private sealed record UpNextResponse(
        [property: JsonPropertyName("show")] ShowResponse? Show,
        [property: JsonPropertyName("progress")] UpNextProgressResponse? Progress);

    private sealed record UpNextProgressResponse(
        [property: JsonPropertyName("next_episode")] EpisodeResponse? NextEpisode);
}
