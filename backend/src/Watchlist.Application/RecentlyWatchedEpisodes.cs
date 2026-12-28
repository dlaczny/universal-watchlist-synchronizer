using System.Collections.Concurrent;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Remembers episodes that were just marked or unmarked at the source, so the app shows them before
/// the next sync, and nothing saves them twice.
/// </summary>
public sealed class RecentlyWatchedEpisodes(TimeProvider timeProvider)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<LibraryEpisode, Change> changes = new();

    /// <param name="watchedAt">Time of the play, or null when the play was taken back.</param>
    public void Set(LibraryEpisode episode, DateTimeOffset? watchedAt)
    {
        changes[episode] = new Change(watchedAt, timeProvider.GetUtcNow());
    }

    /// <summary>Whether the episode was marked or unmarked lately, or null without a recent change.</summary>
    public bool? IsWatched(LibraryEpisode episode)
    {
        return Find(episode) is { } change ? change.WatchedAt is not null : null;
    }

    public TvShow Apply(TvShow show)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (show.TmdbId is not int tmdbId || !changes.Keys.Any(episode => episode.SeriesTmdbId == tmdbId))
        {
            return show;
        }

        TvSeasonProgress[] seasons = show.Seasons.Select(season => Apply(season, tmdbId)).ToArray();
        int difference = seasons.Sum(season => season.CompletedEpisodes)
            - show.Seasons.Sum(season => season.CompletedEpisodes);
        return difference == 0
            ? show
            : show with
            {
                Seasons = seasons,
                CompletedEpisodes = show.CompletedEpisodes + difference,
                // Worked out again from the changed episodes.
                NextEpisode = null,
                SourceMembership = show.SourceMembership is { } membership
                    ? membership with { ScrobNextUp = true }
                    : null
            };
    }

    private TvSeasonProgress Apply(TvSeasonProgress season, int tmdbId)
    {
        TvEpisodeProgress[] episodes = season.Episodes
            .Select(episode => Find(new LibraryEpisode(tmdbId, episode.SeasonNumber, episode.EpisodeNumber)) is { } change
                && change.WatchedAt is not null != episode.Watched
                    ? episode with { Watched = change.WatchedAt is not null, WatchedAt = change.WatchedAt }
                    : episode)
            .ToArray();
        int difference = episodes.Count(episode => episode.Watched) - season.Episodes.Count(episode => episode.Watched);
        return difference == 0
            ? season
            : season with { Episodes = episodes, CompletedEpisodes = season.CompletedEpisodes + difference };
    }

    private Change? Find(LibraryEpisode episode)
    {
        return changes.TryGetValue(episode, out Change? change) && timeProvider.GetUtcNow() - change.At < Lifetime
            ? change
            : null;
    }

    private sealed record Change(DateTimeOffset? WatchedAt, DateTimeOffset At);
}
