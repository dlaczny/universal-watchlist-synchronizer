namespace Watchlist.Application;

/// <summary>
/// Keeps ratings and the movie watchlist of Trakt like those in Letterboxd, and tells the phone about movies
/// that only Trakt has. Letterboxd cannot be changed from here, so the user adds them there.
/// </summary>
public sealed class MovieMirrorService(
    IMovieMirrorRepository repository,
    IDiaryEntryClient diaryClient,
    ILetterboxdWatchlistClient watchlistClient,
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktMovieMirrorClient trakt,
    TimeProvider timeProvider,
    IPhoneNotifier? notifier = null)
{
    /// <summary>
    /// The user gets a reminder to rate a movie right after watching it, so this message is only for movies
    /// that were still not added after that.
    /// </summary>
    public static readonly TimeSpan MissingAge = TimeSpan.FromDays(3);

    /// <summary>Series on the watchlist download by themselves, so there must always be room for new ones.</summary>
    public const int ReservedForSeries = 25;

    /// <summary>More removals at once look like an incomplete answer.</summary>
    private const int MaximumRemovals = 20;

    private const int BatchSize = 100;

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Returns null when the diary cannot be read.</summary>
    /// <param name="preview">Only says what would change.</param>
    public async Task<MovieMirrorResult?> RunAsync(bool preview, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (await diaryClient.GetEntriesAsync(cancellationToken) is not { } diary)
            {
                return null;
            }

            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            MovieMirrorState state = await repository.GetAsync(cancellationToken);
            state = state with { Watched = state.Watched.Union(diary.Select(entry => entry.TmdbId)).ToHashSet() };

            MovieRating[] ratings = diary
                .Where(entry => entry.Rating is not null)
                .GroupBy(entry => entry.TmdbId)
                .Select(movie => movie.OrderByDescending(entry => entry.LoggedAt).ThenByDescending(entry => entry.WatchedOn).First())
                .Select(entry => new MovieRating(entry.TmdbId, entry.Rating!.Value, entry.LoggedAt))
                .Where(rating => state.Ratings.GetValueOrDefault(rating.TmdbId) != rating.Rating)
                .ToArray();
            if (!preview && ratings.Length > 0)
            {
                IReadOnlyList<int> unknown = await trakt.RateMoviesAsync(accessToken, ratings, cancellationToken);
                state = WithRatings(state, ratings.Where(rating => !unknown.Contains(rating.TmdbId)));
            }

            if (!preview)
            {
                await repository.SaveAsync(state, cancellationToken);
            }

            TraktLimits limits = await trakt.GetLimitsAsync(accessToken, cancellationToken);
            int others = await trakt.CountOtherWatchlistItemsAsync(accessToken, cancellationToken);
            IReadOnlyList<TraktMovie> traktList = await trakt.GetWatchlistMoviesAsync(accessToken, cancellationToken);
            HashSet<int>? wanted = await ReadWatchlistAsync(cancellationToken);
            HashSet<int> present = traktList.Select(movie => movie.TmdbId).ToHashSet();
            // A movie that was copied before and left Trakt was watched or removed there, so it stays away.
            int[] added = (wanted ?? []).Except(present).Except(state.Listed).ToArray();
            int[] gone = wanted is null ? [] : state.Listed.Except(wanted).ToArray();
            int[] removed = gone.Intersect(present).ToArray();
            string? blocked = wanted is null ? "unavailable"
                : gone.Length > MaximumRemovals ? "too_many_removals"
                : added.Length > 0 && limits.WatchlistItems is int limit
                    && present.Count - removed.Length + others + added.Length > limit - ReservedForSeries ? "limit"
                : null;
            if (blocked is not null)
            {
                added = blocked == "limit" && preview ? added : [];
                // Removals make room, so a full watchlist does not stop them.
                removed = blocked == "limit" ? removed : [];
            }

            if (!preview && wanted is not null && blocked is null or "limit")
            {
                foreach (int[] batch in removed.Chunk(BatchSize))
                {
                    await trakt.RemoveFromWatchlistAsync(accessToken, batch, cancellationToken);
                }

                state = state with { Listed = state.Listed.Except(gone).ToHashSet() };
                foreach (int[] batch in added.Chunk(BatchSize))
                {
                    await trakt.AddToWatchlistAsync(accessToken, batch, cancellationToken);
                    state = state with { Listed = state.Listed.Union(batch).ToHashSet() };
                    await repository.SaveAsync(state, cancellationToken);
                }

                // Movies that were on both lists are followed from now on too.
                state = state with { Listed = state.Listed.Union(wanted!.Intersect(present)).ToHashSet() };
                await repository.SaveAsync(state, cancellationToken);
            }

            IReadOnlyList<MissingMovie> missing = state.HasExport
                ? await FindMissingAsync(accessToken, state, traktList, wanted, cancellationToken)
                : [];
            int reported = 0;
            if (!preview)
            {
                state = state with
                {
                    Missing = missing.Where(movie => !state.Reported.Contains(movie.Key)).ToArray()
                };
                (state, reported) = await ReportAsync(state, cancellationToken);
                await repository.SaveAsync(state, cancellationToken);
            }

            return new MovieMirrorResult(
                ratings.Length, added.Length, removed.Length, blocked, others, limits, missing, reported);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Takes an export of Letterboxd, which has movies without a date and older ratings.</summary>
    public async Task<LetterboxdExportResult> ImportAsync(
        LetterboxdExport export,
        bool preview,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            MovieMirrorState state = await repository.GetAsync(cancellationToken);
            int before = state.Watched.Count;
            state = state with
            {
                HasExport = state.HasExport || export.Watched.Count > 0,
                Watched = state.Watched.Union(export.Watched).ToHashSet()
            };
            MovieRating[] ratings = [];
            List<int> unknown = [];
            if (export.Ratings.Count > 0)
            {
                string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
                Dictionary<int, int> rated = (await trakt.GetMovieRatingsAsync(accessToken, cancellationToken))
                    .DistinctBy(movie => movie.TmdbId)
                    .ToDictionary(movie => movie.TmdbId, movie => movie.Rating);
                // The feed is newer than an export, so its ratings stay.
                ratings = export.Ratings
                    .Where(rating => !state.Ratings.ContainsKey(rating.TmdbId)
                        && rated.GetValueOrDefault(rating.TmdbId) != rating.Rating)
                    .ToArray();
                if (!preview)
                {
                    foreach (MovieRating[] batch in ratings.Chunk(BatchSize))
                    {
                        unknown.AddRange(await trakt.RateMoviesAsync(accessToken, batch, cancellationToken));
                    }
                }
            }

            if (!preview)
            {
                await repository.SaveAsync(state, cancellationToken);
            }

            return new LetterboxdExportResult(
                state.Watched.Count - before,
                ratings.Length - unknown.Count,
                unknown);
        }
        finally
        {
            gate.Release();
        }
    }

    private static MovieMirrorState WithRatings(MovieMirrorState state, IEnumerable<MovieRating> ratings)
    {
        Dictionary<int, int> copied = new(state.Ratings);
        foreach (MovieRating rating in ratings)
        {
            copied[rating.TmdbId] = rating.Rating;
        }

        return state with { Ratings = copied };
    }

    /// <summary>Returns null when the watchlist cannot be read, or is empty, which looks like a failure.</summary>
    private async Task<HashSet<int>?> ReadWatchlistAsync(CancellationToken cancellationToken)
    {
        try
        {
            HashSet<int> movies = (await watchlistClient.GetMoviesAsync(cancellationToken))
                .Select(movie => int.TryParse(movie.SourceId, out int id) ? id : 0)
                .Where(id => id > 0)
                .ToHashSet();
            return movies.Count > 0 ? movies : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<MissingMovie>> FindMissingAsync(
        string accessToken,
        MovieMirrorState state,
        IReadOnlyList<TraktMovie> traktList,
        HashSet<int>? wanted,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        Dictionary<string, DateTimeOffset> since = state.Missing.ToDictionary(movie => movie.Key, movie => movie.Since);
        IReadOnlyList<TraktMovie> watched = await trakt.GetWatchedMovieTitlesAsync(accessToken, cancellationToken);
        HashSet<int> watchedIds = watched.Select(movie => movie.TmdbId).ToHashSet();
        IEnumerable<TraktMovie> rated = (await trakt.GetMovieRatingsAsync(accessToken, cancellationToken))
            .Where(movie => !watchedIds.Contains(movie.TmdbId))
            .Select(movie => new TraktMovie(movie.TmdbId, movie.Title));
        IEnumerable<TraktMovie> listed = wanted is null
            ? []
            : traktList.Where(movie => !wanted.Contains(movie.TmdbId) && !state.Listed.Contains(movie.TmdbId));
        return watched.Select(movie => ("watched", movie))
            .Concat(rated.Select(movie => ("rated", movie)))
            .Concat(listed.Select(movie => ("list", movie)))
            .Where(entry => !state.Watched.Contains(entry.movie.TmdbId))
            .Select(entry => (Key: $"{entry.Item1}:{entry.movie.TmdbId}", entry.movie.Title))
            .DistinctBy(entry => entry.Key)
            .Select(entry => new MissingMovie(entry.Key, entry.Title, since.GetValueOrDefault(entry.Key, now)))
            .ToArray();
    }

    private async Task<(MovieMirrorState State, int Reported)> ReportAsync(
        MovieMirrorState state,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        MissingMovie[] due = state.Missing.Where(movie => now - movie.Since >= MissingAge).ToArray();
        int hour = timeProvider.GetLocalNow().Hour;
        if (due.Length == 0
            || notifier is null
            || hour is < ReadyToWatchService.FirstHour or >= ReadyToWatchService.LastHour
            || !await notifier.SendAsync(
                "Brakuje na Letterboxd",
                string.Join('\n', due.Select(ToLine)),
                cancellationToken,
                due.Length == 1 ? $"https://letterboxd.com/tmdb/{due[0].Key.Split(':')[1]}" : null))
        {
            return (state, 0);
        }

        return (state with
        {
            Missing = state.Missing.Except(due).ToArray(),
            Reported = state.Reported.Union(due.Select(movie => movie.Key)).ToHashSet()
        }, due.Length);
    }

    private static string ToLine(MissingMovie movie)
    {
        return movie.Key.Split(':')[0] switch
        {
            "list" => $"{movie.Title} (do obejrzenia)",
            "rated" => $"{movie.Title} (oceniony)",
            _ => $"{movie.Title} (obejrzany)"
        };
    }
}
