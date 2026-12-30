using System.Globalization;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>Stores which titles were already handled, and which wait for the morning.</summary>
public interface IRatingReminderRepository
{
    /// <summary>Returns null until the first run.</summary>
    Task<ReadyToWatchState?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(ReadyToWatchState state, CancellationToken cancellationToken);
}

/// <param name="Movies">TMDB IDs.</param>
/// <param name="Shows">TMDB IDs of series that were rated as a whole.</param>
public sealed record RatedTitles(
    IReadOnlySet<int> Movies,
    IReadOnlySet<int> Shows,
    IReadOnlySet<(int ShowTmdbId, int SeasonNumber)> Seasons);

public interface IRatedTitlesSource
{
    /// <summary>Returns null when the ratings cannot be read now.</summary>
    Task<RatedTitles?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reminds once to rate a movie or a whole season that was just watched. Movies are rated in Letterboxd,
/// and series in Trakt.
/// </summary>
public sealed class RatingReminderService(
    IRatingReminderRepository repository,
    IPlaybackClient playbackClient,
    IDiaryEntryClient diaryClient,
    ITvShowReadRepository tvRepository,
    IVodPlayRepository vodPlays,
    IPhoneNotifier notifier,
    TimeProvider timeProvider,
    IRatedTitlesSource? ratedTitles = null)
{
    /// <summary>Older plays are not news, for example an imported history.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(2);

    /// <summary>A title counts as watched at 90%, so this lets it end first.</summary>
    public static readonly TimeSpan MinimumAge = TimeSpan.FromMinutes(15);

    /// <summary>Nobody finishes more titles between two runs, so more of them are an import.</summary>
    public const int MaximumAtOnce = 5;

    private const int RecentVodPlays = 200;

    /// <summary>Returns the number of titles in the message that was sent now.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (await playbackClient.GetAsync(cancellationToken) is not { } playback
            || await diaryClient.GetEntriesAsync(cancellationToken) is not { } diary)
        {
            return 0;
        }

        // While streaming apps are only on trial, their plays are not in Trakt, so they are added here.
        VodPlay[] vod = (await vodPlays.GetRecentAsync(RecentVodPlays, cancellationToken))
            .Where(play => play is { Status: VodPlayStatus.Certain, Matches.Count: 1 })
            .ToArray();
        PublishedTvGeneration? published = await tvRepository.GetPublishedAsync(cancellationToken);
        HashSet<string> rated = diary.Where(entry => entry.Rated).Select(entry => MovieKey(entry.TmdbId)).ToHashSet();
        ReadyTitle[] watched = FindMovies(playback, diary, vod)
            .Where(movie => !rated.Contains(movie.Key))
            .Concat(FindSeasons(published?.Shows ?? [], vod))
            .DistinctBy(title => title.Key)
            .ToArray();

        ReadyToWatchState? saved = await repository.GetAsync(cancellationToken);
        HashSet<string> known = (saved?.Known ?? []).ToHashSet();
        ReadyTitle[] added = watched.Where(title => known.Add(title.Key)).ToArray();
        bool isNews = saved is not null && added.Length <= MaximumAtOnce;
        ReadyToWatchState state = new(
            [.. saved?.Known ?? [], .. added.Select(title => title.Key)],
            // A movie may get its rating while the message waits.
            [.. (saved?.Waiting ?? []).Where(title => !rated.Contains(title.Key)), .. isNews ? added : []]);
        if (saved is null || added.Length > 0 || state.Waiting.Count != saved.Waiting.Count)
        {
            await repository.SaveAsync(state, cancellationToken);
        }

        int hour = timeProvider.GetLocalNow().Hour;
        if (state.Waiting.Count == 0
            || hour is < ReadyToWatchService.FirstHour or >= ReadyToWatchService.LastHour)
        {
            return 0;
        }

        // Checked last, so a rating given while the message waited counts too.
        if (ratedTitles is not null)
        {
            if (await ratedTitles.GetAsync(cancellationToken) is not { } ratings)
            {
                return 0;
            }

            state = state with { Waiting = state.Waiting.Where(title => !IsRated(title.Key, ratings)).ToArray() };
        }

        if (state.Waiting.Count > 0
            && !await notifier.SendAsync(
                "Nie zapomnij ocenić",
                string.Join('\n', state.Waiting.Select(title => title.Title)),
                cancellationToken,
                state.Waiting.Count == 1 ? ToLink(state.Waiting[0].Key) : null))
        {
            return 0;
        }

        await repository.SaveAsync(state with { Waiting = [] }, cancellationToken);
        return state.Waiting.Count;
    }

    private IEnumerable<ReadyTitle> FindMovies(
        PlaybackLibrary playback,
        IReadOnlyList<DiaryEntry> diary,
        IEnumerable<VodPlay> vod)
    {
        IEnumerable<(int TmdbId, string? Title)> plex = playback.Movies.SelectMany(
            movie => movie.Where(item => item is { Finished: true, InProgress: false } && IsRecent(item.LastPlayedAt)),
            (movie, item) => (movie.Key, item.Title));
        return plex
            .Concat(diary.Where(entry => IsRecent(entry.LoggedAt)).Select(entry => (entry.TmdbId, entry.Title)))
            .Concat(vod
                .Where(play => !play.Matches[0].IsSeries && IsRecent(play.Report.WatchedAt))
                .Select(play => (play.Matches[0].TmdbId, Title: (string?)play.Matches[0].Title)))
            .Where(movie => !string.IsNullOrWhiteSpace(movie.Title))
            .Select(movie => new ReadyTitle(MovieKey(movie.TmdbId), movie.Title!));
    }

    /// <summary>Seasons that have no episode left, also when the last ones were seen in a streaming app.</summary>
    private IEnumerable<ReadyTitle> FindSeasons(IEnumerable<TvShow> shows, IEnumerable<VodPlay> vod)
    {
        Dictionary<(int, int?, int?), DateTimeOffset> streamed = vod
            .Where(play => play.Matches[0].IsSeries)
            .GroupBy(play => (play.Matches[0].TmdbId, play.Matches[0].SeasonNumber, play.Matches[0].EpisodeNumber))
            .ToDictionary(plays => plays.Key, plays => plays.Max(play => play.Report.WatchedAt));
        foreach (TvShow show in shows.Where(show => show.TmdbId is not null))
        {
            foreach (TvSeasonProgress season in show.Seasons.Where(season => season.SeasonNumber > 0
                && !season.HasKnownFutureEpisode
                && season.Episodes.Count > 0))
            {
                (bool Watched, DateTimeOffset? At)[] plays = season.Episodes
                    .Select(episode => streamed.TryGetValue(
                        (show.TmdbId!.Value, season.SeasonNumber, episode.EpisodeNumber), out DateTimeOffset at)
                        && !(episode.WatchedAt > at)
                            ? (true, at)
                            : (episode.Watched, episode.WatchedAt))
                    .ToArray();
                if (plays.All(play => play.Watched) && IsRecent(plays.Max(play => play.At)))
                {
                    yield return new ReadyTitle(
                        $"season:{show.TmdbId}:{season.SeasonNumber}",
                        $"{show.Title}, sezon {season.SeasonNumber}");
                }
            }
        }
    }

    private bool IsRecent(DateTimeOffset? time)
    {
        TimeSpan? age = timeProvider.GetUtcNow() - time;
        return age >= MinimumAge && age <= MaximumAge;
    }

    private static bool IsRated(string key, RatedTitles ratings)
    {
        string[] parts = key.Split(':');
        int tmdbId = int.Parse(parts[1], CultureInfo.InvariantCulture);
        return parts[0] == "movie"
            ? ratings.Movies.Contains(tmdbId)
            : ratings.Shows.Contains(tmdbId)
                || ratings.Seasons.Contains((tmdbId, int.Parse(parts[2], CultureInfo.InvariantCulture)));
    }

    private static string MovieKey(int tmdbId) => $"movie:{tmdbId}";

    /// <summary>Both services find a title by its TMDB ID.</summary>
    private static string ToLink(string key)
    {
        string[] parts = key.Split(':');
        return parts[0] == "movie"
            ? $"https://letterboxd.com/tmdb/{parts[1]}"
            : $"https://trakt.tv/search/tmdb/{parts[1]}?id_type=show";
    }
}
