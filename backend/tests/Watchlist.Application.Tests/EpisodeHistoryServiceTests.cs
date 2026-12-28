using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class EpisodeHistoryServiceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");

    private readonly FakeHistoryClient trakt = new();
    private readonly RecentlyWatchedEpisodes recent = new(new FixedTimeProvider());
    private readonly TvShow show = CreateShow();

    [Fact]
    public async Task MarkWatchedAsync_SavesOnlyAiredUnwatchedEpisodesOnce()
    {
        EpisodeHistoryService service = CreateService();
        EpisodeHistoryRequest request = new(5, [new(1, 1), new(1, 2), new(1, 3), new(1, 4), new(9, 9)]);

        EpisodeHistoryResult first = await service.MarkWatchedAsync(request, CancellationToken.None);
        EpisodeHistoryResult second = await service.MarkWatchedAsync(request, CancellationToken.None);

        // Episode 1 was watched before and episode 4 has not aired.
        first.Should().BeEquivalentTo(new EpisodeHistoryResult(EpisodeHistoryStatus.Saved, [new(1, 2), new(1, 3)]));
        second.Status.Should().Be(EpisodeHistoryStatus.NothingToChange);
        trakt.Added.Should().Equal(new LibraryEpisode(5, 1, 2), new LibraryEpisode(5, 1, 3));
        TvShow updated = recent.Apply(show);
        updated.CompletedEpisodes.Should().Be(3);
        updated.Seasons[0].Episodes.Select(episode => episode.Watched).Should().Equal(true, true, true, false);
    }

    [Fact]
    public async Task UndoAsync_RemovesOnlyEpisodesSavedHere()
    {
        EpisodeHistoryService service = CreateService();
        await service.MarkWatchedAsync(new(5, [new(1, 2)]), CancellationToken.None);

        EpisodeHistoryResult undone = await service.UndoAsync(new(5, [new(1, 1), new(1, 2)]), CancellationToken.None);

        undone.Episodes.Should().Equal(new EpisodeNumber(1, 2));
        trakt.Removed.Should().Equal(new LibraryEpisode(5, 1, 2));
        recent.Apply(show).CompletedEpisodes.Should().Be(1);
    }

    [Fact]
    public async Task SaveLibraryPlaysAsync_SavesRecentUnwatchedPlaysOnce()
    {
        EpisodeHistoryService service = CreateService(new Dictionary<LibraryEpisode, LibraryItem>
        {
            [new(5, 1, 1)] = new("a", Now.AddHours(-1)),
            [new(5, 1, 2)] = new("b", Now.AddHours(-1)),
            [new(5, 1, 3)] = new("c", Now.AddDays(-30)),
            [new(6, 1, 1)] = new("d", Now.AddHours(-2)),
            [new(6, 1, 2)] = new("e")
        });

        (await service.SaveLibraryPlaysAsync(CancellationToken.None)).Should().Be(2);
        (await service.SaveLibraryPlaysAsync(CancellationToken.None)).Should().Be(0);

        trakt.Added.Should().BeEquivalentTo([new LibraryEpisode(5, 1, 2), new LibraryEpisode(6, 1, 1)]);
    }

    [Fact]
    public async Task MarkWatchedAsync_WhenTraktFails_ChangesNothing()
    {
        trakt.Fails = true;

        EpisodeHistoryResult result = await CreateService()
            .MarkWatchedAsync(new(5, [new(1, 2)]), CancellationToken.None);

        result.Status.Should().Be(EpisodeHistoryStatus.Unavailable);
        recent.Apply(show).Should().BeSameAs(show);
    }

    private EpisodeHistoryService CreateService(Dictionary<LibraryEpisode, LibraryItem>? library = null)
    {
        return new EpisodeHistoryService(
            new StubShows(show),
            new StubTokens(),
            trakt,
            new StubLibrary(new SeriesLibrary("server", library ?? [])),
            recent,
            new FixedTimeProvider());
    }

    private static TvShow CreateShow()
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvEpisodeProgress[] episodes = Enumerable.Range(1, 4)
            .Select(number => TvEpisodeProgress.CreateV3(
                number, 1, number, "Episode", number == 4 ? Now.AddDays(7) : Now.AddYears(-1), number == 1,
                number == 1 ? Now.AddDays(-9) : null))
            .ToArray();
        return TvShow.CreateV3(
            5, null, null, TvIdentityStatus.Verified, "Show", 2020, null, null, null, "returning_series",
            new TvSourceMembership(true, false), 3, 1, null, null,
            [new TvSeasonProgress(1, 3, 1, true, availability, episodes)], availability,
            TvLifecycleState.Active, null, 1, 0, Now, Now, Now, "generation");
    }

    private sealed class FakeHistoryClient : ITraktHistoryClient
    {
        public List<LibraryEpisode> Added { get; } = [];

        public List<LibraryEpisode> Removed { get; } = [];

        public bool Fails { get; set; }

        public Task AddEpisodesAsync(
            string accessToken,
            IReadOnlyDictionary<LibraryEpisode, DateTimeOffset> episodes,
            CancellationToken cancellationToken)
        {
            if (Fails)
            {
                throw new TraktUnavailableException();
            }

            Added.AddRange(episodes.Keys);
            return Task.CompletedTask;
        }

        public Task RemoveEpisodesAsync(
            string accessToken,
            IReadOnlyCollection<LibraryEpisode> episodes,
            CancellationToken cancellationToken)
        {
            Removed.AddRange(episodes);
            return Task.CompletedTask;
        }
    }

    private sealed class StubTokens : ITraktAccessTokenProvider
    {
        public Task<string> GetValidAccessTokenAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult("token");
        }

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class StubLibrary(SeriesLibrary library) : ISeriesLibraryCache
    {
        public Task<SeriesLibrary> GetAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(library);
        }
    }

    private sealed class StubShows(TvShow show) : ITvShowReadRepository
    {
        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<PublishedTvGeneration?>(new PublishedTvGeneration(null!, [show]));
        }

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
        {
            return Task.FromResult<TvShow?>(show);
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
