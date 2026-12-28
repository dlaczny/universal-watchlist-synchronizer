using Watchlist.Domain;

namespace Watchlist.Application;

public enum EpisodeHistoryStatus
{
    Saved = 0,
    NothingToChange = 1,
    NotConnected = 2,
    Unavailable = 3
}

public sealed record EpisodeNumber(int SeasonNumber, int Number);

public sealed record EpisodeHistoryRequest(int TmdbId, IReadOnlyList<EpisodeNumber> Episodes);

/// <param name="Episodes">Episodes that changed. The same list takes the change back.</param>
public sealed record EpisodeHistoryResult(EpisodeHistoryStatus Status, IReadOnlyList<EpisodeNumber> Episodes);

public interface ITraktHistoryClient
{
    /// <summary>Adds plays to the account. Trakt does not detect duplicates, so send each play once.</summary>
    Task AddEpisodesAsync(
        string accessToken,
        IReadOnlyDictionary<LibraryEpisode, DateTimeOffset> episodes,
        CancellationToken cancellationToken);

    /// <summary>Removes every play of the episodes from the account.</summary>
    Task RemoveEpisodesAsync(
        string accessToken,
        IReadOnlyCollection<LibraryEpisode> episodes,
        CancellationToken cancellationToken);
}

/// <summary>Saves watched episodes to the connected Trakt account.</summary>
public sealed class EpisodeHistoryService(
    ITvShowReadRepository tvRepository,
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktHistoryClient historyClient,
    ISeriesLibraryCache libraryCache,
    RecentlyWatchedEpisodes recent,
    TimeProvider timeProvider)
{
    /// <summary>Older plays in the library are left alone, so a first run does not rewrite the history.</summary>
    private static readonly TimeSpan LibraryWindow = TimeSpan.FromDays(3);

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Marks the episodes that have aired and are not watched yet.</summary>
    public Task<EpisodeHistoryResult> MarkWatchedAsync(
        EpisodeHistoryRequest request,
        CancellationToken cancellationToken)
    {
        return ChangeAsync(request, async episodes =>
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            IReadOnlyDictionary<LibraryEpisode, TvEpisodeProgress> known = await GetEpisodesAsync(cancellationToken);
            LibraryEpisode[] unwatched = episodes
                .Where(episode => known.GetValueOrDefault(episode) is { } progress
                    && progress.AiredAt <= now
                    && !(recent.IsWatched(episode) ?? progress.Watched))
                .ToArray();
            if (unwatched.Length > 0)
            {
                await SaveAsync(unwatched.ToDictionary(episode => episode, _ => now), cancellationToken);
            }

            return unwatched;
        });
    }

    /// <summary>
    /// Takes back plays that were saved here lately. They were the only plays of their episodes, so
    /// no older history is lost.
    /// </summary>
    public Task<EpisodeHistoryResult> UndoAsync(EpisodeHistoryRequest request, CancellationToken cancellationToken)
    {
        return ChangeAsync(request, async episodes =>
        {
            LibraryEpisode[] saved = episodes.Where(episode => recent.IsWatched(episode) == true).ToArray();
            if (saved.Length > 0)
            {
                string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
                await historyClient.RemoveEpisodesAsync(accessToken, saved, cancellationToken);
                foreach (LibraryEpisode episode in saved)
                {
                    recent.Set(episode, null);
                }
            }

            return saved;
        });
    }

    private async Task<EpisodeHistoryResult> ChangeAsync(
        EpisodeHistoryRequest request,
        Func<IReadOnlyList<LibraryEpisode>, Task<LibraryEpisode[]>> change)
    {
        await gate.WaitAsync();
        try
        {
            LibraryEpisode[] changed = await change(request.Episodes
                .Select(episode => new LibraryEpisode(request.TmdbId, episode.SeasonNumber, episode.Number))
                .Distinct()
                .ToArray());
            return new EpisodeHistoryResult(
                changed.Length == 0 ? EpisodeHistoryStatus.NothingToChange : EpisodeHistoryStatus.Saved,
                changed.Select(episode => new EpisodeNumber(episode.SeasonNumber, episode.EpisodeNumber)).ToArray());
        }
        catch (TraktNotConnectedException)
        {
            return new EpisodeHistoryResult(EpisodeHistoryStatus.NotConnected, []);
        }
        catch (Exception exception) when (IsTraktFailure(exception))
        {
            return new EpisodeHistoryResult(EpisodeHistoryStatus.Unavailable, []);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Saves episodes that were watched in the library lately and returns their number.</summary>
    public async Task<int> SaveLibraryPlaysAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            DateTimeOffset since = timeProvider.GetUtcNow() - LibraryWindow;
            SeriesLibrary library = await libraryCache.GetAsync(cancellationToken);
            IReadOnlyDictionary<LibraryEpisode, TvEpisodeProgress> known = await GetEpisodesAsync(cancellationToken);
            if (known.Count == 0)
            {
                // Without the source's history a play could be saved twice.
                return 0;
            }

            Dictionary<LibraryEpisode, DateTimeOffset> plays = library.Episodes
                .Where(entry => entry.Value.WatchedAt >= since
                    && entry.Key.SeasonNumber > 0
                    && known.GetValueOrDefault(entry.Key)?.Watched != true
                    && recent.IsWatched(entry.Key) is null)
                .ToDictionary(entry => entry.Key, entry => entry.Value.WatchedAt!.Value);
            if (plays.Count > 0)
            {
                await SaveAsync(plays, cancellationToken);
            }

            return plays.Count;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsTraktFailure(Exception exception)
    {
        return exception is TraktNotConnectedException
            or TraktUnavailableException
            or TraktRateLimitedException
            or TraktPersistenceUnavailableException
            or TraktParseException;
    }

    private async Task SaveAsync(
        IReadOnlyDictionary<LibraryEpisode, DateTimeOffset> plays,
        CancellationToken cancellationToken)
    {
        string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
        await historyClient.AddEpisodesAsync(accessToken, plays, cancellationToken);
        foreach ((LibraryEpisode episode, DateTimeOffset watchedAt) in plays)
        {
            recent.Set(episode, watchedAt);
        }
    }

    private async Task<IReadOnlyDictionary<LibraryEpisode, TvEpisodeProgress>> GetEpisodesAsync(
        CancellationToken cancellationToken)
    {
        PublishedTvGeneration? generation = await tvRepository.GetPublishedAsync(cancellationToken);
        return (generation?.Shows ?? [])
            .Where(show => show.TmdbId is not null)
            .SelectMany(show => show.Seasons.SelectMany(season => season.Episodes).Select(episode => (
                Key: new LibraryEpisode(show.TmdbId!.Value, episode.SeasonNumber, episode.EpisodeNumber),
                Episode: episode)))
            .DistinctBy(entry => entry.Key)
            .ToDictionary(entry => entry.Key, entry => entry.Episode);
    }
}
