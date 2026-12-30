using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class RatingReminderServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly Fakes fakes = new() { State = new ReadyToWatchState([], []) };

    [Fact]
    public async Task RunAsync_FirstTime_OnlyRemembersWhatWasWatched()
    {
        fakes.State = null;
        fakes.AddPlexMovie(1, "Old", Now.AddHours(-1));

        (await RunAsync()).Should().Be(0);

        fakes.Messages.Should().BeEmpty();
        fakes.State!.Known.Should().Equal("movie:1");
    }

    [Fact]
    public async Task RunAsync_RemindsOnceAboutAMovieAndLinksToIt()
    {
        fakes.AddPlexMovie(1, "Film", Now.AddHours(-1));
        fakes.AddPlexMovie(2, "Long ago", Now.AddDays(-3));
        fakes.AddPlexMovie(3, "Now playing", Now.AddMinutes(-5));

        (await RunAsync()).Should().Be(1);
        (await RunAsync()).Should().Be(0);

        fakes.Messages.Should().Equal(("Film", "https://letterboxd.com/tmdb/1"));
    }

    [Fact]
    public async Task RunAsync_LeavesOutRatedMovies_AlsoWhileTheMessageWaits()
    {
        fakes.AddPlexMovie(1, "Rated later", Now.AddHours(-13));
        fakes.AddPlexMovie(2, "Rated", Now.AddHours(-13));
        fakes.Diary.Add(Entry(2, "Rated", true, Now.AddHours(-13)));
        fakes.Diary.Add(Entry(3, "Cinema", false, Now.AddHours(-13)));

        (await RunAsync(Now.AddHours(-10))).Should().Be(0);
        fakes.State!.Waiting.Select(title => title.Title).Should().Equal("Rated later", "Cinema");
        fakes.Diary.Add(Entry(1, "Rated later", true, Now));
        (await RunAsync()).Should().Be(1);

        fakes.Messages.Should().Equal(("Cinema", "https://letterboxd.com/tmdb/3"));
    }

    [Fact]
    public async Task RunAsync_RemindsAboutAWholeSeason()
    {
        fakes.Shows.Add(Show(5, false, Now.AddDays(-9), Now.AddHours(-2)));
        fakes.Shows.Add(Show(6, false, Now.AddHours(-2), null));
        fakes.Shows.Add(Show(7, true, Now.AddHours(-3), Now.AddHours(-2)));
        fakes.Shows.Add(Show(8, false, Now.AddDays(-900), Now.AddDays(-800)));
        fakes.Shows.Add(Show(9, false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));

        (await RunAsync()).Should().Be(1);

        fakes.Messages.Should().Equal(("Show 5, sezon 1", "https://trakt.tv/search/tmdb/5?id_type=show"));
    }

    [Fact]
    public async Task RunAsync_CountsCertainPlaysInStreamingApps()
    {
        fakes.Shows.Add(Show(5, false, Now.AddDays(-9), null));
        fakes.Shows.Add(Show(6, false, Now.AddDays(-9), null));
        fakes.AddVodPlay(VodPlayStatus.Certain, new VodMatch(true, 5, "Show 5", 1, 2, null, null));
        fakes.AddVodPlay(VodPlayStatus.Uncertain, new VodMatch(true, 6, "Show 6", 1, 2, null, null));
        fakes.AddVodPlay(VodPlayStatus.Certain, new VodMatch(false, 9, "Film", null, null, null, null));

        (await RunAsync()).Should().Be(2);

        fakes.Messages.Should().Equal(("Film\nShow 5, sezon 1", null));
    }

    [Fact]
    public async Task RunAsync_LeavesOutTitlesRatedInTrakt()
    {
        fakes.AddPlexMovie(1, "Rated film", Now.AddHours(-1));
        fakes.Shows.Add(Show(5, false, Now.AddHours(-2)));
        fakes.Shows.Add(Show(6, false, Now.AddHours(-2)));
        fakes.Shows.Add(Show(7, false, Now.AddHours(-2)));
        fakes.Ratings = null;
        (await RunAsync()).Should().Be(0);
        fakes.State!.Waiting.Should().HaveCount(4);

        fakes.Ratings = new RatedTitles(
            new HashSet<int> { 1 }, new HashSet<int> { 5 }, new HashSet<(int, int)> { (6, 1), (7, 2) });
        (await RunAsync()).Should().Be(1);

        fakes.Messages.Should().ContainSingle().Which.Message.Should().Be("Show 7, sezon 1");
        fakes.State.Waiting.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_WhenEverythingIsRated_SendsNothing()
    {
        fakes.AddPlexMovie(1, "Rated film", Now.AddHours(-1));
        fakes.Ratings = new RatedTitles(new HashSet<int> { 1 }, new HashSet<int>(), new HashSet<(int, int)>());

        (await RunAsync()).Should().Be(0);

        fakes.Messages.Should().BeEmpty();
        fakes.State!.Waiting.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_ManyTitlesAtOnce_AreAnImport()
    {
        foreach (int id in Enumerable.Range(1, RatingReminderService.MaximumAtOnce + 1))
        {
            fakes.Shows.Add(Show(id, false, Now.AddHours(-2), Now.AddHours(-2)));
        }

        (await RunAsync()).Should().Be(0);
        (await RunAsync()).Should().Be(0);

        fakes.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_AfterAFailure_KeepsTheMessage()
    {
        fakes.AddPlexMovie(1, "Film", Now.AddHours(-1));
        fakes.PhoneFails = true;
        (await RunAsync()).Should().Be(0);
        fakes.PhoneFails = false;

        (await RunAsync()).Should().Be(1);
    }

    private Task<int> RunAsync(DateTimeOffset? now = null)
    {
        return new RatingReminderService(fakes, fakes, fakes, fakes, fakes, fakes, new UtcClock(now ?? Now), fakes)
            .RunAsync(CancellationToken.None);
    }

    private static DiaryEntry Entry(int tmdbId, string title, bool rated, DateTimeOffset loggedAt)
    {
        return new DiaryEntry($"{tmdbId}", tmdbId, new DateOnly(2026, 12, 29), loggedAt, false)
        {
            Title = title,
            Rated = rated
        };
    }

    private static TvShow Show(int tmdbId, bool hasFutureEpisode, params DateTimeOffset?[] watchedAt)
    {
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvEpisodeProgress[] episodes = watchedAt
            .Select((time, index) => TvEpisodeProgress.CreateV3(
                tmdbId * 100 + index, 1, index + 1, null, Now.AddYears(-1), time is not null, time))
            .ToArray();
        int watched = episodes.Count(episode => episode.Watched);
        return TvShow.CreateV3(
            tmdbId, null, null, TvIdentityStatus.Verified, $"Show {tmdbId}", 2020, null, null, null, "ended",
            new TvSourceMembership(false, false), episodes.Length, watched, null, null,
            [new TvSeasonProgress(1, episodes.Length, watched, hasFutureEpisode, availability, episodes)],
            availability, TvLifecycleState.Active, null, 1, 0, Now, Now, Now, "generation");
    }

    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Fakes
        : IRatingReminderRepository, IPlaybackClient, IDiaryEntryClient, ITvShowReadRepository, IVodPlayRepository,
            IPhoneNotifier, IRatedTitlesSource
    {
        private readonly List<(int TmdbId, PlaybackItem Item)> movies = [];
        private readonly List<VodPlay> vodPlays = [];

        public ReadyToWatchState? State { get; set; }

        public List<DiaryEntry> Diary { get; } = [];

        public List<TvShow> Shows { get; } = [];

        public RatedTitles? Ratings { get; set; } =
            new(new HashSet<int>(), new HashSet<int>(), new HashSet<(int, int)>());

        public bool PhoneFails { get; set; }

        public List<(string Message, string? Link)> Messages { get; } = [];

        public void AddPlexMovie(int tmdbId, string title, DateTimeOffset playedAt)
            => movies.Add((tmdbId, new PlaybackItem(Now.AddDays(-9), playedAt, true, false) { Title = title }));

        public void AddVodPlay(VodPlayStatus status, VodMatch match)
            => vodPlays.Add(new VodPlay(
                new VodPlayReport(Guid.NewGuid(), "app", null, null, null, null, null, null, 0, 0, Now.AddHours(-1)),
                status,
                [match]));

        Task<ReadyToWatchState?> IRatingReminderRepository.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(State);

        public Task SaveAsync(ReadyToWatchState state, CancellationToken cancellationToken)
        {
            State = state;
            return Task.CompletedTask;
        }

        Task<PlaybackLibrary?> IPlaybackClient.GetAsync(CancellationToken cancellationToken)
            => Task.FromResult<PlaybackLibrary?>(new PlaybackLibrary(
                movies.ToLookup(movie => movie.TmdbId, movie => movie.Item),
                Array.Empty<PlaybackItem>().ToLookup(_ => new LibraryEpisode(0, 0, 0))));

        Task<RatedTitles?> IRatedTitlesSource.GetAsync(CancellationToken cancellationToken) => Task.FromResult(Ratings);

        public Task<IReadOnlyList<DiaryEntry>?> GetEntriesAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DiaryEntry>?>(Diary);

        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
            => Task.FromResult<PublishedTvGeneration?>(new PublishedTvGeneration(null!, Shows));

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<VodPlay?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(VodPlay play, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<VodPlay>> GetRecentAsync(int limit, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<VodPlay>>(vodPlays);

        public Task<bool> SendAsync(
            string title,
            string message,
            CancellationToken cancellationToken,
            string? link = null)
        {
            if (!PhoneFails)
            {
                Messages.Add((message, link));
            }

            return Task.FromResult(!PhoneFails);
        }
    }
}
