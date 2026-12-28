using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Finds the episode to watch now. The source names it only for some series, so for the others
/// it comes from the watched episodes.
/// </summary>
public static class TvNextEpisode
{
    public static TvShow Complete(TvShow show, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (show.NextEpisode is not null || show.LifecycleState != TvLifecycleState.Active)
        {
            return show;
        }

        TvEpisodeProgress[] aired = show.Seasons
            .Where(season => season.SeasonNumber > 0)
            .SelectMany(season => season.Episodes)
            .Where(episode => episode.AiredAt <= now)
            .OrderBy(episode => episode.SeasonNumber)
            .ThenBy(episode => episode.EpisodeNumber)
            .ToArray();
        int lastWatched = Array.FindLastIndex(aired, episode => episode.Watched);
        TvEpisodeProgress? next = aired.Skip(lastWatched + 1).FirstOrDefault()
            ?? aired.FirstOrDefault(episode => !episode.Watched);
        if (next is not null)
        {
            return show with { NextEpisode = next };
        }

        // Nothing is left to continue with.
        return show.SourceMembership is { ScrobNextUp: true } membership
            ? show with { SourceMembership = membership with { ScrobNextUp = false } }
            : show;
    }
}
