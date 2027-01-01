using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class WatchedCleanupTests
{
    private const long Gigabyte = 1_000_000_000;
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly PlaybackItem NeverPlayed = new(Now.AddDays(-100), null, false, false);

    private readonly Fakes fakes = new();

    [Theory]
    [InlineData(31, CleanupStatus.CanBeRemoved)]
    [InlineData(29, CleanupStatus.WatchedRecently)]
    [InlineData(101, CleanupStatus.WatchedBeforeDownload)]
    public async Task Movie_IsRemovedThirtyDaysAfterAPlayOfThisFile(int watchedDaysAgo, CleanupStatus expected)
    {
        fakes.AddMovie(1, 10, new PlaybackItem(Now.AddDays(-100), Now.AddDays(-watchedDaysAgo), true, false));

        (await StatusAsync()).Should().Be(expected);
    }

    [Fact]
    public async Task Movie_WatchedOutsidePlex_CountsFromTheDiary()
    {
        fakes.AddMovie(1, 10, new PlaybackItem(Now.AddDays(-100), null, false, false));
        fakes.Diary = [new WatchedMovie(1, Now.AddDays(-40))];

        (await StatusAsync()).Should().Be(CleanupStatus.CanBeRemoved);
    }

    [Fact]
    public async Task Movie_NeverWatched_IsNotListed()
    {
        fakes.AddMovie(1, 10, new PlaybackItem(Now.AddDays(-100), null, false, false));

        (await Service().PreviewAsync(false, CancellationToken.None))!.Candidates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, null, CleanupStatus.Started)]
    [InlineData(true, null, CleanupStatus.Started)]
    [InlineData(false, 60, CleanupStatus.Started)]
    [InlineData(false, 40, CleanupStatus.CanBeRemoved)]
    public async Task Movie_StoppedInTheMiddle_IsRemovedOnlyWhenFinishedElsewhereLater(
        bool finishedBefore,
        int? diaryDaysAgo,
        CleanupStatus expected)
    {
        fakes.AddMovie(1, 10, new PlaybackItem(Now.AddDays(-100), Now.AddDays(-50), finishedBefore, true));
        fakes.Diary = diaryDaysAgo is int days ? [new WatchedMovie(1, Now.AddDays(-days))] : [];

        (await StatusAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData(15, CleanupStatus.CanBeRemoved)]
    [InlineData(13, CleanupStatus.WatchedRecently)]
    [InlineData(200, CleanupStatus.WatchedBeforeDownload)]
    public async Task Episode_IsRemovedFourteenDaysAfterTraktSaysItWasWatched(int daysAgo, CleanupStatus expected)
    {
        fakes.AddEpisode(5, 1, 1, 10, NeverPlayed);
        fakes.Shows = [Show(5, Now.AddDays(-daysAgo), null)];

        (await StatusAsync()).Should().Be(expected);
    }

    [Fact]
    public async Task Episode_PlayedOnlyInPlex_Stays()
    {
        fakes.AddEpisode(5, 1, 1, 10, new PlaybackItem(Now.AddDays(-100), Now.AddDays(-50), true, false));

        (await Service().PreviewAsync(false, CancellationToken.None))!.Candidates.Should().BeEmpty();
    }

    [Fact]
    public async Task Episode_BeingWatchedAgain_Stays()
    {
        fakes.AddEpisode(5, 1, 1, 10, new PlaybackItem(Now.AddDays(-100), Now.AddDays(-20), true, true));
        fakes.Shows = [Show(5, Now.AddDays(-50), null)];

        (await StatusAsync()).Should().Be(CleanupStatus.Started);
    }

    [Theory]
    [InlineData(true, CleanupStatus.CanBeRemoved)]
    [InlineData(false, CleanupStatus.Started)]
    public async Task File_WithTwoEpisodes_NeedsBoth(bool secondWatched, CleanupStatus expected)
    {
        fakes.AddEpisode(5, 1, 1, 10, NeverPlayed, 2);
        fakes.Shows = [Show(5, Now.AddDays(-50), secondWatched ? Now.AddDays(-50) : null)];

        (await StatusAsync()).Should().Be(expected);
    }

    [Fact]
    public async Task Movie_StillOnTheWatchlist_Stays()
    {
        AddWatchedMovie(1, 10);
        fakes.Watchlist = [1];

        (await StatusAsync()).Should().Be(CleanupStatus.OnWatchlist);
    }

    [Fact]
    public async Task Preview_WithSources_MarksWhatIsHardToReplace()
    {
        AddWatchedMovie(1, 10);
        AddWatchedMovie(2, 5);
        AddWatchedMovie(3, 1);
        fakes.Sources[1] = false;
        fakes.Sources[2] = null;

        (await Service().PreviewAsync(true, CancellationToken.None))!.Candidates
            .Select(candidate => candidate.Status)
            .Should().Equal(CleanupStatus.HardToReplace, CleanupStatus.SourcesUnknown, CleanupStatus.CanBeRemoved);
        fakes.State.Should().BeSameAs(WatchedCleanupState.Empty);
    }

    [Fact]
    public async Task Run_TellsThePhoneAndRemovesAWeekLater()
    {
        AddWatchedMovie(1, 10);

        await RunAsync(Now);
        await RunAsync(Now.AddDays(6));
        fakes.Deleted.Should().BeEmpty();
        fakes.Messages.Should().ContainSingle().Which.Should().StartWith("Movie 1\n");

        (await RunAsync(Now.AddDays(7))).Should().ContainSingle();
        fakes.Deleted.Should().Equal("movie:1");
        fakes.State.Removed.Should().ContainSingle().Which.Key.Should().Be("movie:1");
        fakes.State.Scheduled.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_SearchesOnceForASeasonAndForFiveTitles()
    {
        fakes.AddEpisode(5, 1, 1, 100, NeverPlayed);
        fakes.AddEpisode(5, 1, 2, 100, NeverPlayed);
        fakes.Shows = [Show(5, Now.AddDays(-50), Now.AddDays(-50))];
        foreach (int id in Enumerable.Range(1, 6))
        {
            AddWatchedMovie(id, id);
        }

        await RunAsync(Now);

        fakes.State.Scheduled.Select(scheduled => scheduled.Key).Should().Equal(
            "episode:5:1:1", "episode:5:1:2", "movie:6", "movie:5", "movie:4", "movie:3");
    }

    [Fact]
    public async Task Run_TellsThePhoneOnceADay()
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);
        AddWatchedMovie(2, 10);

        await RunAsync(Now.AddHours(1));
        fakes.Messages.Should().HaveCount(1);
        await RunAsync(Now.AddDays(1));

        fakes.Messages.Should().HaveCount(2);
        fakes.Messages[1].Should().StartWith("Movie 2\n");
    }

    [Fact]
    public async Task Run_AtNightOrWhenThePhoneCannotBeReached_DoesNotStartTheWeek()
    {
        AddWatchedMovie(1, 10);

        await RunAsync(Now.AddHours(-9));
        fakes.State.Scheduled.Single().NoticedAt.Should().BeNull();
        fakes.PhoneFails = true;
        await RunAsync(Now);
        await RunAsync(Now.AddDays(30));

        fakes.State.Scheduled.Single().NoticedAt.Should().BeNull();
        fakes.Deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WithoutAPhone_NeverRemoves()
    {
        AddWatchedMovie(1, 10);

        await Service(Now, false).RunAsync(CancellationToken.None);
        await Service(Now.AddDays(30), false).RunAsync(CancellationToken.None);

        fakes.Deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WhenTheTitleIsKeptAfterTheNotice_LeavesIt()
    {
        AddWatchedMovie(1, 10);
        fakes.AddEpisode(5, 1, 1, 10, NeverPlayed);
        fakes.Shows = [Show(5, Now.AddDays(-50), null)];
        await RunAsync(Now);
        fakes.State.Scheduled.Should().HaveCount(2);

        await fakes.SetKeptAsync("movie:1", true, CancellationToken.None);
        await fakes.SetKeptAsync("series:5", true, CancellationToken.None);
        await RunAsync(Now.AddDays(8));

        fakes.Deleted.Should().BeEmpty();
        fakes.State.Scheduled.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WhenTheTitleIsKeptDuringTheSearch_LeavesIt()
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);
        fakes.OnSearch = () => fakes.Kept.Add("movie:1");

        await RunAsync(Now.AddDays(8));

        fakes.Deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WhenWatchedAgainAfterTheNotice_LeavesIt()
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);
        fakes.Diary = [new WatchedMovie(1, Now.AddDays(3))];

        await RunAsync(Now.AddDays(8));

        fakes.Deleted.Should().BeEmpty();
        fakes.State.Scheduled.Should().ContainSingle().Which.NoticedAt.Should().BeNull();
    }

    [Fact]
    public async Task Run_SchedulesAtOnceAndTellsThePhoneAWeekBeforeTheMonthEnds()
    {
        AddWatchedMovie(1, 10, 1);

        await RunAsync(Now);
        fakes.State.Scheduled.Single().DueAt.Should().Be(Now.AddDays(29));
        await RunAsync(Now.AddDays(21));
        fakes.Messages.Should().BeEmpty();
        await RunAsync(Now.AddDays(22));
        fakes.Messages.Should().ContainSingle();
        await RunAsync(Now.AddDays(28));
        fakes.Deleted.Should().BeEmpty();
        await RunAsync(Now.AddDays(29));

        fakes.Deleted.Should().Equal("movie:1");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Request_RemovesAnyMovieAfterAWeekUnlessItIsKept(bool keptLater, bool removed)
    {
        fakes.AddMovie(1, 10, NeverPlayed);
        fakes.Kept.Add("movie:1");
        fakes.Watchlist = [1];
        fakes.Sources[1] = false;

        (await Service().RequestAsync(new RemovalSelection(true, 1, null, null), CancellationToken.None))
            .Should().ContainSingle();
        fakes.Kept.Should().BeEmpty();
        await RunAsync(Now.AddDays(6));
        fakes.Deleted.Should().BeEmpty();
        if (keptLater)
        {
            await Service().SetKeptAsync("movie:1", true, CancellationToken.None);
        }

        await RunAsync(Now.AddDays(7));

        fakes.Deleted.Should().HaveCount(removed ? 1 : 0);
        fakes.Excluded.Should().Be(removed);
        fakes.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, null, 3)]
    [InlineData(1, null, 2)]
    [InlineData(1, 2, 1)]
    [InlineData(3, null, 0)]
    public async Task Request_CoversASeriesASeasonOrAnEpisode(int? season, int? episode, int files)
    {
        fakes.AddMovie(5, 10, NeverPlayed);
        fakes.AddEpisode(5, 1, 1, 10, NeverPlayed);
        fakes.AddEpisode(5, 1, 2, 10, NeverPlayed);
        fakes.AddEpisode(5, 2, 1, 10, NeverPlayed);
        fakes.AddEpisode(6, 1, 1, 10, NeverPlayed);
        fakes.Kept.Add("series:5");

        (await Service().RequestAsync(new RemovalSelection(false, 5, season, episode), CancellationToken.None))
            .Should().HaveCount(files);

        fakes.Requests.Should().OnlyContain(request => request.Key.StartsWith("episode:5:"));
        fakes.Kept.Should().HaveCount(season is null ? 0 : 1);
    }

    [Fact]
    public async Task Run_ForgetsARequestWhoseFileIsGone()
    {
        fakes.Requests.Add(new RemovalRequest("movie:1", "Movie 1", 1, Now.AddDays(-1)));

        await RunAsync(Now);

        fakes.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WhenSourcesDisappearedDuringTheWeek_LeavesIt()
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);

        fakes.Sources[1] = null;
        await RunAsync(Now.AddDays(8));
        fakes.State.Scheduled.Should().ContainSingle();
        fakes.Sources[1] = false;
        await RunAsync(Now.AddDays(8));

        fakes.Deleted.Should().BeEmpty();
        fakes.State.Scheduled.Should().BeEmpty();
        fakes.State.HardToReplace.Should().ContainKey("movie:1");
    }

    [Fact]
    public async Task Run_WhenHardToReplace_TakesTheNextTitle()
    {
        AddWatchedMovie(1, 20);
        AddWatchedMovie(2, 10);
        fakes.Sources[1] = false;

        await RunAsync(Now);

        fakes.State.Scheduled.Single().Key.Should().Be("movie:2");
        fakes.State.HardToReplace.Should().ContainKey("movie:1");
    }

    [Fact]
    public async Task Run_WhenDeletingFails_TriesAgainAndStillRemembersTheTitle()
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);
        fakes.DeleteFails = true;

        (await RunAsync(Now.AddDays(8))).Should().BeEmpty();
        fakes.State.Scheduled.Should().ContainSingle();
        fakes.State.Removed.Should().ContainSingle();
        fakes.DeleteFails = false;
        (await RunAsync(Now.AddDays(8))).Should().ContainSingle();

        fakes.State.Removed.Should().ContainSingle();
    }

    [Theory]
    [InlineData("stored")]
    [InlineData("playback")]
    [InlineData("shows")]
    public async Task Run_WhenSomethingCannotBeRead_ChangesNothing(string missing)
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);
        fakes.Missing = missing;

        await RunAsync(Now.AddDays(8));

        fakes.Deleted.Should().BeEmpty();
        fakes.State.Scheduled.Should().ContainSingle();
    }

    [Fact]
    public async Task Run_KeepsDiaryEntriesThatLeftTheFeed()
    {
        fakes.AddMovie(1, 10, new PlaybackItem(Now.AddDays(-100), null, false, false));
        fakes.Diary = [new WatchedMovie(1, Now.AddDays(-40))];
        await RunAsync(Now);
        fakes.Diary = null;

        (await RunAsync(Now.AddDays(8))).Should().ContainSingle();
    }

    [Fact]
    public async Task ClearSchedule_ForgetsNoticesOnly()
    {
        AddWatchedMovie(1, 10);
        await RunAsync(Now);

        await Service().ClearScheduleAsync(CancellationToken.None);

        fakes.State.Scheduled.Should().BeEmpty();
    }

    private void AddWatchedMovie(int id, int gigabytes, int daysAgo = 50)
    {
        fakes.AddMovie(id, gigabytes, new PlaybackItem(Now.AddDays(-400), Now.AddDays(-daysAgo), true, false));
    }

    private async Task<CleanupStatus> StatusAsync()
    {
        return (await Service().PreviewAsync(false, CancellationToken.None))!.Candidates.Single().Status;
    }

    [Theory]
    [InlineData(-1, false, false, true)]
    [InlineData(1, false, false, false)]
    [InlineData(-1, true, false, false)]
    [InlineData(-1, false, true, false)]
    public async Task MissingMovie_LeavesRadarrWhenItWasWatchedAfterItWasAdded(
        int addedAfterWatching, bool onWatchlist, bool kept, bool expected)
    {
        fakes.MissingMovies.Add(new MovieWithoutFile(7, 1, "Movie", Now.AddDays(-10 + addedAfterWatching)));
        fakes.Diary = [new WatchedMovie(1, Now.AddDays(-10))];
        fakes.Watchlist = onWatchlist ? [1] : [];
        if (kept)
        {
            fakes.Kept.Add("movie:1");
        }

        await RunAsync(Now);

        fakes.RemovedMissing.Should().Equal(expected ? [1] : Array.Empty<int>());
        fakes.Deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingMovie_NotWatched_Stays()
    {
        fakes.MissingMovies.Add(new MovieWithoutFile(7, 1, "Movie", Now.AddDays(-10)));
        fakes.Diary = [new WatchedMovie(2, Now)];

        await RunAsync(Now);

        fakes.RemovedMissing.Should().BeEmpty();
    }

    private Task<IReadOnlyList<RemovedTitle>> RunAsync(DateTimeOffset now)
    {
        return Service(now).RunAsync(CancellationToken.None);
    }

    private WatchedCleanupService Service(DateTimeOffset? now = null, bool phone = true)
    {
        UtcClock clock = new(now ?? Now);
        return new WatchedCleanupService(
            fakes, fakes, fakes, fakes, fakes, fakes, fakes, new RecentlyWatchedEpisodes(clock), clock, phone ? fakes : null);
    }

    private static TvShow Show(int tmdbId, DateTimeOffset? first, DateTimeOffset? second)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvEpisodeProgress[] episodes = new[] { 1, 2 }
            .Select(number => (Number: number, WatchedAt: number == 1 ? first : second))
            .Select(episode => TvEpisodeProgress.CreateV3(
                episode.Number, 1, episode.Number, "Episode", Now.AddYears(-1), episode.WatchedAt is not null, episode.WatchedAt))
            .ToArray();
        int watched = episodes.Count(episode => episode.Watched);
        return TvShow.CreateV3(
            tmdbId, null, null, TvIdentityStatus.Verified, "Show", 2020, null, null, null, "ended",
            new TvSourceMembership(false, false), 2, watched, null, null,
            [new TvSeasonProgress(1, 2, watched, false, availability, episodes)],
            availability, TvLifecycleState.Active, null, 1, 0, Now, Now, Now, "generation");
    }

    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Fakes
        : IWatchedCleanupRepository, IStoredTitlesClient, IPlaybackClient, IMovieDiaryClient, ITvShowReadRepository,
            IWatchlistReadRepository, IRemovalRequestRepository, IPhoneNotifier
    {
        private readonly List<StoredTitle> titles = [];
        private readonly List<(int Id, PlaybackItem Item)> movies = [];
        private readonly List<(LibraryEpisode Id, PlaybackItem Item)> episodes = [];

        public WatchedCleanupState State { get; set; } = WatchedCleanupState.Empty;

        public HashSet<string> Kept { get; } = [];

        public IReadOnlyList<WatchedMovie>? Diary { get; set; } = [];

        public IReadOnlyList<TvShow> Shows { get; set; } = [];

        public Dictionary<int, bool?> Sources { get; } = [];

        public int[] Watchlist { get; set; } = [];

        public string? Missing { get; set; }

        public bool PhoneFails { get; set; }

        public bool DeleteFails { get; set; }

        public Action? OnSearch { get; set; }

        public List<string> Messages { get; } = [];

        public List<string> Deleted { get; } = [];

        public void AddMovie(int id, int gigabytes, PlaybackItem item)
        {
            titles.Add(new StoredTitle(id, id, id, null, $"Movie {id}", gigabytes * Gigabyte));
            movies.Add((id, item));
        }

        public void AddEpisode(int id, int season, int first, int gigabytes, PlaybackItem item, int count = 1)
        {
            int[] numbers = Enumerable.Range(first, count).ToArray();
            titles.Add(new StoredTitle(id, first, id, season, $"Show {id} E{first}", gigabytes * Gigabyte)
            {
                Episodes = numbers
            });
            episodes.AddRange(numbers.Select(number => (new LibraryEpisode(id, season, number), item)));
        }

        public Task<IReadOnlyList<WatchlistItem>> GetItemsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<WatchlistItem>>(Watchlist
                .Select(id => new WatchlistItem(
                    $"movie-{id}", MediaType.Movie, WatchlistSource.Letterboxd, id.ToString(), "Movie", null, null, null,
                    null, ReleaseStatus.Released, AvailabilityStatus.AvailableOnPlex, Now, Now))
                .ToArray());

        Task<WatchedCleanupState> IWatchedCleanupRepository.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(State);

        public Task SaveAsync(WatchedCleanupState state, CancellationToken cancellationToken)
        {
            State = state;
            return Task.CompletedTask;
        }

        public Task<IReadOnlySet<string>> GetKeptAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlySet<string>>(Kept);

        public Task SetKeptAsync(string keepKey, bool kept, CancellationToken cancellationToken)
        {
            _ = kept ? Kept.Add(keepKey) : Kept.Remove(keepKey);
            return Task.CompletedTask;
        }

        Task<StoredTitles?> IStoredTitlesClient.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(Missing == "stored" ? null : new StoredTitles(1000 * Gigabyte, 500 * Gigabyte, titles.ToArray())
            {
                MissingMovies = MissingMovies
            });

        public List<MovieWithoutFile> MissingMovies { get; } = [];

        public List<int> RemovedMissing { get; } = [];

        public Task<bool> RemoveMissingAsync(MovieWithoutFile movie, CancellationToken cancellationToken)
        {
            RemovedMissing.Add(movie.TmdbId);
            return Task.FromResult(true);
        }

        public Task<bool?> CanDownloadAgainAsync(StoredTitle title, CancellationToken cancellationToken)
        {
            OnSearch?.Invoke();
            return Task.FromResult(Sources.TryGetValue(title.TmdbId, out bool? available) ? available : true);
        }

        public List<RemovalRequest> Requests { get; } = [];

        public bool Excluded { get; private set; }

        public Task<IReadOnlyList<RemovalRequest>> GetRequestsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<RemovalRequest>>(Requests.ToArray());

        public Task AddRequestsAsync(IReadOnlyList<RemovalRequest> requests, CancellationToken cancellationToken)
        {
            Requests.AddRange(requests);
            return Task.CompletedTask;
        }

        public Task RemoveRequestsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
        {
            Requests.RemoveAll(request => keys.Contains(request.Key));
            return Task.CompletedTask;
        }

        public Task<bool> DeleteFilesAsync(StoredTitle title, bool onWatchlist, CancellationToken cancellationToken)
        {
            Excluded = onWatchlist;
            if (!DeleteFails)
            {
                Deleted.Add(title.Key);
            }

            return Task.FromResult(!DeleteFails);
        }

        Task<PlaybackLibrary?> IPlaybackClient.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(Missing == "playback"
                ? null
                : new PlaybackLibrary(
                    movies.ToLookup(entry => entry.Id, entry => entry.Item),
                    episodes.ToLookup(entry => entry.Id, entry => entry.Item)));

        Task<IReadOnlyList<WatchedMovie>?> IMovieDiaryClient.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(Diary);

        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
            => Task.FromResult(Missing == "shows" ? null : new PublishedTvGeneration(null!, Shows));

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<bool> SendAsync(
            string title,
            string message,
            CancellationToken cancellationToken,
            string? link = null)
        {
            if (!PhoneFails)
            {
                Messages.Add(message);
            }

            return Task.FromResult(!PhoneFails);
        }
    }
}
