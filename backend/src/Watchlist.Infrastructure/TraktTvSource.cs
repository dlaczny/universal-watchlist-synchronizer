using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>
/// Uses the connected Trakt account as the TV source. It fills the same source contract as Scrob,
/// so the rest of the TV pipeline does not know which service holds the list.
/// </summary>
public sealed class TraktTvSource(
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktTvClient tvClient,
    ITraktProgressClient progressClient,
    ILogger<TraktTvSource> logger) : IScrobTvSourceCollector, ITvSourceFingerprintReader
{
    /// <summary>Trakt has one watchlist, so list IDs from the contract are ignored and this one is reported.</summary>
    public const int WatchlistId = 1;

    // Watched shows carry no event IDs. The episode and its time already identify the newest play.
    private const int UnknownEventId = 1;

    private (TraktActivityCursor Cursor, ScrobTvSourceFingerprint Fingerprint)? latest;

    public async Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
        int listId,
        CancellationToken cancellationToken)
    {
        return await TranslateErrorsAsync(async () =>
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            TraktActivityCursor cursor = await tvClient.GetLastActivitiesAsync(accessToken, cancellationToken);
            return latest is { } known && known.Cursor == cursor
                ? known.Fingerprint
                : (await CollectAsync(accessToken, cursor, cancellationToken)).Fingerprint;
        });
    }

    public async Task<ScrobTvSourceSnapshot> CollectAsync(int listId, CancellationToken cancellationToken)
    {
        return await TranslateErrorsAsync(async () =>
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            TraktActivityCursor cursor = await tvClient.GetLastActivitiesAsync(accessToken, cancellationToken);
            return await CollectAsync(accessToken, cursor, cancellationToken);
        });
    }

    private async Task<ScrobTvSourceSnapshot> CollectAsync(
        string accessToken,
        TraktActivityCursor cursor,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TraktWatchlistShow> watchlist =
            (await tvClient.GetWatchlistAsync(accessToken, cancellationToken)).Items;
        IReadOnlyList<TraktWatchedShow> watched =
            await progressClient.GetWatchedShowsAsync(accessToken, cancellationToken);
        IReadOnlyList<TraktUpNextShow> upNext =
            await progressClient.GetUpNextAsync(accessToken, cancellationToken);
        if (await tvClient.GetLastActivitiesAsync(accessToken, cancellationToken) != cursor)
        {
            throw new ScrobSourceRaceException();
        }

        ScrobWatchlistShow[] shows = watchlist
            .Where(show => show.Ids.TmdbId is not null)
            .Select(show => show.Ids.TmdbId!.Value)
            .Distinct()
            .Order()
            .Select(tmdbId => new ScrobWatchlistShow(tmdbId))
            .ToArray();
        ScrobCompletedEpisode[] episodes = watched
            .Where(show => show.Ids.TmdbId is not null)
            .SelectMany(show => show.Episodes
                .Where(episode => episode.SeasonNumber > 0)
                .Select(episode => new ScrobCompletedEpisode(
                    show.Ids.TmdbId!.Value,
                    episode.SeasonNumber,
                    episode.EpisodeNumber,
                    episode.WatchedAt)))
            .GroupBy(episode => (episode.TmdbId, episode.SeasonNumber, episode.EpisodeNumber))
            .Select(plays => plays.MaxBy(episode => episode.WatchedAt)!)
            .OrderBy(episode => episode.TmdbId)
            .ThenBy(episode => episode.SeasonNumber)
            .ThenBy(episode => episode.EpisodeNumber)
            .ToArray();
        HashSet<int> startedShows = episodes.Select(episode => episode.TmdbId).ToHashSet();
        ScrobNextUpShow[] nextUp = upNext
            .Where(show => show.Ids.TmdbId is int tmdbId
                && startedShows.Contains(tmdbId)
                && show.TmdbEpisodeId is not null
                && show.SeasonNumber > 0)
            .DistinctBy(show => show.Ids.TmdbId)
            .DistinctBy(show => show.TmdbEpisodeId)
            .Select(show => new ScrobNextUpShow(
                show.Ids.TmdbId!.Value,
                show.TmdbEpisodeId!.Value,
                show.SeasonNumber,
                show.EpisodeNumber))
            .OrderBy(show => show.TmdbId)
            .ToArray();

        int withoutTmdbId = watchlist.Count(show => show.Ids.TmdbId is null)
            + watched.Count(show => show.Ids.TmdbId is null);
        if (withoutTmdbId > 0)
        {
            logger.LogWarning("Skipped {Count} Trakt shows without a TMDB ID.", withoutTmdbId);
        }

        ScrobCompletedEpisode? newest = episodes
            .OrderByDescending(episode => episode.WatchedAt)
            .FirstOrDefault();
        ScrobTvSourceFingerprint fingerprint = ScrobTvSourceFingerprintBuilder.Build(
            new ScrobWatchlistRead(WatchlistId, cursor.ShowWatchlistedAt, shows.Length, shows),
            episodes.Length,
            newest is null
                ? null
                : new ScrobCompletedHistoryEvent(
                    UnknownEventId,
                    newest.TmdbId,
                    newest.SeasonNumber,
                    newest.EpisodeNumber,
                    newest.WatchedAt),
            nextUp);
        latest = (cursor, fingerprint);
        return new ScrobTvSourceSnapshot(fingerprint, shows, episodes, nextUp);
    }

    private async Task<T> TranslateErrorsAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception exception) when (exception is TraktNotConnectedException
            or TraktUnavailableException
            or TraktRateLimitedException
            or TraktPersistenceUnavailableException)
        {
            logger.LogWarning("Trakt cannot be read ({ErrorType}).", exception.GetType().Name);
            throw new ScrobSourceUnavailableException();
        }
        catch (TraktParseException)
        {
            throw new ScrobSourceMalformedException();
        }
    }
}
