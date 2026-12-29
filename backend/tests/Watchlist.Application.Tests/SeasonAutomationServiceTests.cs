using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class SeasonAutomationServiceTests
{
    private const int Owned = 119;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");

    private readonly MemoryRepository repository = new();
    private readonly FakeClient client = new();
    private readonly FixedTimeProvider time = new();
    private readonly Dictionary<LibraryEpisode, LibraryItem> library = new() { [new(999, 1, 1)] = new("x") };
    private List<TvShow> shows = [CreateShow(1, watched: 0)];
    private string? removedEpisode;

    [Fact]
    public async Task RunAsync_LeavesSeriesFromTheFirstRunAlone()
    {
        await RunAsync();
        await RunAsync();

        client.Requested.Should().BeEmpty();
        repository.State!.SeenSeries.Should().Equal(1);
    }

    [Fact]
    public async Task RunAsync_DoesNotStartFromAnEmptyWatchlist()
    {
        TvShow known = shows[0];
        shows = [];
        await RunAsync();
        shows = [known];
        await RunAsync();
        await RunAsync();

        client.Requested.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, new[] { 1 })]
    [InlineData(1, new[] { 1 })]
    [InlineData(2, new[] { 1, 2 })]
    [InlineData(4, new[] { 2 })]
    public async Task RunAsync_RequestsOnceWhatIsDue(int watched, int[] seasons)
    {
        await RunAsync();
        shows.Add(CreateShow(2, watched));

        await RunAsync();
        await RunAsync();

        client.Requested.Should().Equal(seasons.Select(season => (2, season)));
    }

    [Fact]
    public async Task RunAsync_DoesNotBringBackEpisodesThatTheCleanupRemoved()
    {
        await RunAsync();
        shows.Add(CreateShow(2, 2));
        removedEpisode = "episode:2:1:1";

        await RunAsync();

        client.Requested.Should().Equal((2, 2));
    }

    [Fact]
    public async Task RunAsync_KeepsFollowingAStartedSeriesThatLeftTheWatchlist()
    {
        await RunAsync();
        shows.Add(CreateShow(2, 0));
        await RunAsync();

        shows[1] = CreateShow(2, 3, watchlist: false);
        await RunAsync();

        client.Requested.Should().Equal((2, 1), (2, 2));
    }

    [Fact]
    public async Task RunAsync_IgnoresStartedSeriesThatWereNeverAdded()
    {
        await RunAsync();
        shows.Add(CreateShow(2, 1, watchlist: false));

        await RunAsync();

        client.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_WhenTheListComesBackAfterAnEmptyRead_RequestsNothing()
    {
        await RunAsync();
        TvShow known = shows[0];
        shows = [CreateShow(3, 0, watchlist: false)];
        await RunAsync();
        shows = [known];

        await RunAsync();

        client.Requested.Should().BeEmpty();
    }

    [Theory]
    [InlineData(TvProviderState.Available, Owned, false)]
    [InlineData(TvProviderState.Available, 8, true)]
    [InlineData(TvProviderState.ConfirmedUnavailable, null, true)]
    [InlineData(TvProviderState.Unknown, null, true)]
    [InlineData(TvProviderState.Stale, null, false)]
    public async Task RunAsync_DownloadsOnlyWhatCannotBeStreamed(TvProviderState state, int? provider, bool requested)
    {
        await RunAsync();
        shows.Add(CreateShow(2, 0, availability: new TvProviderAvailability(state, "PL", Now, null,
            provider is int id ? [new TvProviderOffer(id, "Service", TvProviderCategory.Flatrate, null)] : [])));

        await RunAsync();

        client.Requested.Should().HaveCount(requested ? 1 : 0);
    }

    [Theory]
    [InlineData(TvProviderState.ConfirmedUnavailable, true)]
    [InlineData(TvProviderState.Unknown, true)]
    [InlineData(TvProviderState.Stale, false)]
    [InlineData(TvProviderState.Available, false)]
    public async Task RunAsync_WhenTheSeasonHasNoAvailability_UsesTheSeries(
        TvProviderState seriesState,
        bool requested)
    {
        await RunAsync();
        shows.Add(CreateShow(2, 0, availability: TvProviderAvailability.Unknown("PL")) with
        {
            Availability = new TvProviderAvailability(seriesState, "PL", Now, null, [])
        });

        await RunAsync();

        client.Requested.Should().HaveCount(requested ? 1 : 0);
    }

    [Fact]
    public async Task RunAsync_WhenEpisodesAreInTheLibrary_RequestsNothing()
    {
        await RunAsync();
        shows.Add(CreateShow(2, 1));
        foreach (int episode in new[] { 2, 3, 4 })
        {
            library[new(2, 1, episode)] = new("e");
        }

        await RunAsync();

        client.Requested.Should().BeEmpty();
        repository.State!.Followed.Single().Seasons.Single().Result.Should().Be(SeriesDownloadResult.AlreadyDownloaded);
    }

    [Fact]
    public async Task RunAsync_WhenTheLibraryOrSpaceIsMissing_Waits()
    {
        await RunAsync();
        shows.Add(CreateShow(2, 0));
        client.FreeBytes = SeasonAutomationService.MinimumFreeBytes;
        await RunAsync();
        client.FreeBytes = null;
        await RunAsync();
        client.FreeBytes = long.MaxValue;
        library.Clear();
        await RunAsync();
        client.Requested.Should().BeEmpty();

        library[new(999, 1, 1)] = new("x");
        await RunAsync();
        client.Requested.Should().Equal((2, 1));
    }

    [Fact]
    public async Task RunAsync_TriesAgainAfterAFailure()
    {
        await RunAsync();
        shows.Add(CreateShow(2, 0));
        client.Result = SeriesDownloadResult.Unavailable;
        await RunAsync();
        client.Result = SeriesDownloadResult.Added;
        await RunAsync();
        await RunAsync();

        client.Requested.Should().Equal((2, 1), (2, 1));
    }

    [Fact]
    public async Task RunAsync_RequestsEverythingAtOnceWhileThereIsSpace()
    {
        await RunAsync();
        shows.AddRange(Enumerable.Range(10, 8).Select(id => CreateShow(id, 0)));
        client.FreeBytes = SeasonAutomationService.MinimumFreeBytes + 3 * SeasonAutomationService.SeasonBytes;

        await RunAsync();
        client.Requested.Should().HaveCount(3);

        client.FreeBytes = long.MaxValue;
        await RunAsync();
        client.Requested.Should().HaveCount(8);
    }

    private Task RunAsync()
    {
        return CreateService().RunAsync(CancellationToken.None);
    }

    private SeasonAutomationService CreateService()
    {
        RecentlyWatchedEpisodes recent = new(time);
        StubShows repositoryOfShows = new(shows);
        return new SeasonAutomationService(
            repository,
            repositoryOfShows,
            new StubSelection(),
            new StubLibrary(new SeriesLibrary("server", library)),
            client,
            new SeriesRequestService(client, repositoryOfShows, recent),
            recent,
            time,
            new StubCleanup(removedEpisode));
    }

    private sealed class StubCleanup(string? removed) : IWatchedCleanupRepository
    {
        public Task<WatchedCleanupState> GetAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(WatchedCleanupState.Empty with
            {
                Removed = removed is null ? [] : [new RemovedTitle(removed, "Show", 1, Now)]
            });
        }

        public Task SaveAsync(WatchedCleanupState state, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<IReadOnlySet<string>> GetKeptAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task SetKeptAsync(string keepKey, bool kept, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    /// <summary>Creates three seasons with four aired episodes each.</summary>
    private static TvShow CreateShow(
        int tmdbId,
        int watched,
        bool watchlist = true,
        TvProviderAvailability? availability = null)
    {
        availability ??= new TvProviderAvailability(TvProviderState.ConfirmedUnavailable, "PL", Now, null, []);
        TvSeasonProgress[] seasons = Enumerable.Range(1, 3).Select(season =>
        {
            TvEpisodeProgress[] episodes = Enumerable.Range(1, 4).Select(number =>
            {
                bool seen = (season - 1) * 4 + number <= watched;
                return TvEpisodeProgress.CreateV3(
                    season * 100 + number, season, number, "Episode", Now.AddYears(-1), seen, seen ? Now : null);
            }).ToArray();
            return new TvSeasonProgress(
                season, 4, episodes.Count(episode => episode.Watched), false, availability, episodes);
        }).ToArray();
        return TvShow.CreateV3(
            tmdbId, null, null, TvIdentityStatus.Verified, "Show", 2020, null, null, null, "ended",
            new TvSourceMembership(watchlist, watched > 0), 12, watched, null, null,
            seasons, availability, TvLifecycleState.Active, null, 1, 0, Now, Now, Now, "generation");
    }

    private sealed class MemoryRepository : ISeasonAutomationRepository
    {
        public SeasonAutomationState? State { get; private set; }

        public Task<SeasonAutomationState?> GetAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(State);
        }

        public Task SaveAsync(SeasonAutomationState state, CancellationToken cancellationToken)
        {
            State = state;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClient : ISeriesDownloadClient
    {
        public List<(int TmdbId, int Season)> Requested { get; } = [];

        public SeriesDownloadResult Result { get; set; } = SeriesDownloadResult.Added;

        public long? FreeBytes { get; set; } = long.MaxValue;

        public Task<SeriesDownloadPreviewResult> PreviewAsync(int tmdbId, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<SeriesDownloadResult> RequestSeasonAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken)
        {
            Requested.Add((tmdbId, seasonNumber));
            return Task.FromResult(Result);
        }

        public Task<DownloadStatus> GetSeasonStatusAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<long?> GetFreeBytesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(FreeBytes);
        }
    }

    private sealed class StubShows(IReadOnlyList<TvShow> shows) : ITvShowReadRepository
    {
        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<PublishedTvGeneration?>(new PublishedTvGeneration(null!, shows));
        }

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class StubSelection : IStreamingServiceSelectionRepository
    {
        public Task<IReadOnlyList<int>?> GetAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<int>?>([Owned]);
        }

        public Task SaveAsync(IReadOnlyList<int> providerIds, CancellationToken cancellationToken)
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

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
