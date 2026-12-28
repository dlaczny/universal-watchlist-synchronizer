using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class TvNextEpisodeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-28T00:00:00Z");

    [Theory]
    [InlineData("", 1, 1)]
    [InlineData("1x1", 1, 2)]
    [InlineData("1x1,1x2", 2, 1)]
    [InlineData("2x1", 2, 2)]
    [InlineData("1x1,2x1,2x2", 1, 2)]
    public void Complete_FindsTheEpisodeToWatchNow(string watched, int season, int episode)
    {
        TvEpisodeProgress? next = TvNextEpisode.Complete(CreateShow(watched), Now).NextEpisode;

        (next!.SeasonNumber, next.EpisodeNumber).Should().Be((season, episode));
    }

    [Fact]
    public void Complete_WhenOnlyFutureEpisodesRemain_LeavesItEmpty()
    {
        TvNextEpisode.Complete(CreateShow("1x1,1x2,2x1,2x2"), Now).NextEpisode.Should().BeNull();
    }

    [Fact]
    public void Complete_KeepsTheEpisodeFromTheSource()
    {
        TvShow show = CreateShow("1x1");
        show = show with { NextEpisode = show.Seasons[1].Episodes[1] };

        TvNextEpisode.Complete(show, Now).Should().BeSameAs(show);
    }

    private static TvShow CreateShow(string watched)
    {
        string[] keys = watched.Split(',');
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvSeasonProgress[] seasons = new[] { 1, 2 }
            .Select(season =>
            {
                // The third episode of season 2 has not aired.
                TvEpisodeProgress[] episodes = Enumerable.Range(1, season == 1 ? 2 : 3)
                    .Select(number =>
                    {
                        bool seen = keys.Contains($"{season}x{number}");
                        return TvEpisodeProgress.CreateV3(
                            season * 100 + number,
                            season,
                            number,
                            "Episode",
                            number == 3 ? Now.AddDays(7) : Now.AddYears(-1),
                            seen,
                            seen ? Now.AddDays(-1) : null);
                    })
                    .ToArray();
                return new TvSeasonProgress(
                    season,
                    2,
                    episodes.Count(episode => episode.Watched),
                    season == 2,
                    availability,
                    episodes);
            })
            .ToArray();
        return TvShow.CreateV3(
            1, null, null, TvIdentityStatus.Verified, "Show", 2020, null, null, null, "ended",
            new TvSourceMembership(true, false), 4, 0, null, null, seasons, availability,
            TvLifecycleState.Active, null, 1, 0, Now, Now, Now, "generation");
    }
}
