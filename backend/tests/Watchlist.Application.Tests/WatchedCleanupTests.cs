using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class WatchedCleanupTests
{
    private const long Gigabyte = 1_000_000_000;
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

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
    [InlineData(15, 20, CleanupStatus.CanBeRemoved)]
    [InlineData(13, 90, CleanupStatus.WatchedRecently)]
    [InlineData(20, null, CleanupStatus.Started)]
    [InlineData(20, 200, CleanupStatus.Started)]
    [InlineData(200, 200, CleanupStatus.WatchedBeforeDownload)]
    public async Task Season_NeedsEveryEpisodeAndFourteenDaysAfterTheLast(
        int firstDaysAgo,
        int? secondDaysAgo,
        CleanupStatus expected)
    {
        fakes.AddSeason(5, 1, 10, true, firstDaysAgo, secondDaysAgo);

        (await StatusAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData(4, CleanupStatus.WatchedRecently)]
    [InlineData(32, CleanupStatus.CanBeRemoved)]
    public async Task Movie_OpenedAgainAfterItWasFinished_WaitsFromThatDay(int openedDaysAgo, CleanupStatus expected)
    {
        fakes.AddMovie(1, 10, new PlaybackItem(Now.AddDays(-100), Now.AddDays(-openedDaysAgo), false, false));
        fakes.Diary = [new WatchedMovie(1, Now.AddDays(-35))];

        (await StatusAsync()).Should().Be(expected);
    }

    [Fact]
    public async Task Season_StillAiring_Stays()
    {
        fakes.AddSeason(5, 1, 10, false, 20, 20);

        (await StatusAsync()).Should().Be(CleanupStatus.SeasonIncomplete);
    }

    [Fact]
    public async Task Season_WithAnEpisodeThatPlexDoesNotShow_Stays()
    {
        fakes.AddSeason(5, 1, 10, true, 20);

        (await StatusAsync()).Should().Be(CleanupStatus.SeasonIncomplete);
    }

    [Fact]
    public async Task Season_WatchedInTrakt_IsRemoved()
    {
        fakes.AddSeason(5, 1, 10, true, null, null);
        fakes.Shows = [Show(5, Now.AddDays(-20))];

        (await StatusAsync()).Should().Be(CleanupStatus.CanBeRemoved);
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
    public async Task Run_BelowTheLimit_DoesNothingAndForgetsOldNotices()
    {
        AddWatchedMovie(1, 10);
        fakes.FreeBytes = 200 * Gigabyte;
        fakes.State = fakes.State with { Scheduled = [new ScheduledRemoval("movie:1", "Movie 1", 1, Now.AddDays(-8))] };

        await RunAsync(Now);

        fakes.Deleted.Should().BeEmpty();
        fakes.Messages.Should().BeEmpty();
        fakes.State.Scheduled.Should().BeEmpty();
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
    public async Task Run_TakesTheLargestAndOldestFirstAndOnlyAsMuchAsNeeded()
    {
        fakes.FreeBytes = 185 * Gigabyte;
        AddWatchedMovie(1, 10);
        AddWatchedMovie(2, 20);
        AddWatchedMovie(3, 12, 300);

        await RunAsync(Now);

        fakes.State.Scheduled.Select(scheduled => scheduled.Key).Should().Equal("movie:3", "movie:2");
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
        fakes.AddSeason(5, 1, 10, true, 50, 50);
        fakes.FreeBytes = 181 * Gigabyte;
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
        fakes.State.Scheduled.Should().BeEmpty();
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

    private Task<IReadOnlyList<RemovedTitle>> RunAsync(DateTimeOffset now)
    {
        return Service(now).RunAsync(CancellationToken.None);
    }

    private WatchedCleanupService Service(DateTimeOffset? now = null, bool phone = true)
    {
        UtcClock clock = new(now ?? Now);
        return new WatchedCleanupService(
            fakes, fakes, fakes, fakes, fakes, new RecentlyWatchedEpisodes(clock), clock, phone ? fakes : null);
    }

    private static TvShow Show(int tmdbId, DateTimeOffset watchedAt)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvEpisodeProgress[] episodes = new[] { 1, 2 }
            .Select(number => TvEpisodeProgress.CreateV3(number, 1, number, "Episode", Now.AddYears(-1), true, watchedAt))
            .ToArray();
        return TvShow.CreateV3(
            tmdbId, null, null, TvIdentityStatus.Verified, "Show", 2020, null, null, null, "ended",
            new TvSourceMembership(false, false), 2, 2, null, null,
            [new TvSeasonProgress(1, 2, 2, false, availability, episodes)],
            availability, TvLifecycleState.Active, null, 1, 0, Now, Now, Now, "generation");
    }

    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Fakes
        : IWatchedCleanupRepository, IStoredTitlesClient, IPlaybackClient, IMovieDiaryClient, ITvShowReadRepository, IPhoneNotifier
    {
        private readonly List<StoredTitle> titles = [];
        private readonly List<(int Id, PlaybackItem Item)> movies = [];
        private readonly List<(LibraryEpisode Id, PlaybackItem Item)> episodes = [];

        public WatchedCleanupState State { get; set; } = WatchedCleanupState.Empty;

        public HashSet<string> Kept { get; } = [];

        public IReadOnlyList<WatchedMovie>? Diary { get; set; } = [];

        public IReadOnlyList<TvShow> Shows { get; set; } = [];

        public Dictionary<int, bool?> Sources { get; } = [];

        public long FreeBytes { get; set; } = 195 * Gigabyte;

        public string? Missing { get; set; }

        public bool PhoneFails { get; set; }

        public bool DeleteFails { get; set; }

        public Action? OnSearch { get; set; }

        public List<string> Messages { get; } = [];

        public List<string> Deleted { get; } = [];

        public void AddMovie(int id, int gigabytes, PlaybackItem item)
        {
            titles.Add(new StoredTitle(id, id, null, $"Movie {id}", gigabytes * Gigabyte));
            movies.Add((id, item));
        }

        public void AddSeason(int id, int season, int gigabytes, bool complete, params int?[] watchedDaysAgo)
        {
            titles.Add(new StoredTitle(id, id, season, $"Show {id}", gigabytes * Gigabyte, complete, 2));
            episodes.AddRange(watchedDaysAgo.Select((days, index) => (
                new LibraryEpisode(id, season, index + 1),
                new PlaybackItem(Now.AddDays(-100), days is int ago ? Now.AddDays(-ago) : null, days is not null, false))));
        }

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
            => Task.FromResult(Missing == "stored" ? null : new StoredTitles(1000 * Gigabyte, FreeBytes, titles.ToArray()));

        public Task<bool?> CanDownloadAgainAsync(StoredTitle title, CancellationToken cancellationToken)
        {
            OnSearch?.Invoke();
            return Task.FromResult(Sources.TryGetValue(title.TmdbId, out bool? available) ? available : true);
        }

        public Task<bool> DeleteFilesAsync(StoredTitle title, CancellationToken cancellationToken)
        {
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

        public Task<bool> SendAsync(string title, string message, CancellationToken cancellationToken)
        {
            if (!PhoneFails)
            {
                Messages.Add(message);
            }

            return Task.FromResult(!PhoneFails);
        }
    }
}
