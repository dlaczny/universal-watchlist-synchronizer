using FluentAssertions;
using Watchlist.Application;

namespace Watchlist.Application.Tests;

public sealed class MovieMirrorServiceTests
{
    private readonly Fakes fakes = new();
    private readonly MutableClock clock = new() { Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero) };

    [Fact]
    public async Task RunAsync_CopiesTheNewestRatingOnceAndAgainWhenItChanges()
    {
        fakes.Diary = [Entry(1, 6, 2), Entry(1, 9, 1), Entry(2, null, 1)];

        (await RunAsync())!.Ratings.Should().Be(1);
        (await RunAsync())!.Ratings.Should().Be(0);
        fakes.Diary = [Entry(1, 8, 1)];
        (await RunAsync())!.Ratings.Should().Be(1);

        fakes.Rated.Select(rating => (rating.TmdbId, rating.Rating)).Should().Equal((1, 9), (1, 8));
    }

    [Fact]
    public async Task RunAsync_CopiesTheWatchlistAndRemovesOnlyWhatItAdded()
    {
        fakes.Wanted = [1, 2];
        fakes.TraktList = [2, 50];
        await RunAsync();
        fakes.TraktList.Should().BeEquivalentTo([1, 2, 50]);

        fakes.Wanted = [2, 3];
        await RunAsync();
        fakes.TraktList.Should().BeEquivalentTo([2, 3, 50]);

        // Trakt drops a movie that was watched, while Letterboxd may still have it.
        fakes.TraktList.Remove(3);
        await RunAsync();
        fakes.TraktList.Should().BeEquivalentTo([2, 50]);
    }

    [Fact]
    public async Task RunAsync_WhenTheLimitIsTooLow_AddsNothingAndSaysSo()
    {
        fakes.Wanted = Enumerable.Range(1, 80).ToHashSet();
        fakes.OtherItems = 5;
        fakes.Limit = 100;

        (await RunAsync())!.WatchlistBlocked.Should().Be("limit");
        fakes.TraktList.Should().BeEmpty();
        fakes.Limit = 110;
        (await RunAsync())!.WatchlistBlocked.Should().BeNull();
        fakes.TraktList.Should().HaveCount(80);
    }

    [Fact]
    public async Task RunAsync_DoesNotRemoveManyMoviesOrTrustAnEmptyWatchlist()
    {
        fakes.Wanted = Enumerable.Range(1, 50).ToHashSet();
        await RunAsync();

        fakes.Wanted = [1];
        (await RunAsync())!.WatchlistBlocked.Should().Be("too_many_removals");
        fakes.Wanted = [];
        (await RunAsync())!.WatchlistBlocked.Should().Be("unavailable");

        fakes.TraktList.Should().HaveCount(50);
    }

    [Fact]
    public async Task RunAsync_Preview_ChangesNothing()
    {
        fakes.Diary = [Entry(1, 6, 1)];
        fakes.Wanted = [5];

        MovieMirrorResult? result = await RunAsync(preview: true);

        result.Should().BeEquivalentTo(new { Ratings = 1, AddedToWatchlist = 1 });
        fakes.Rated.Should().BeEmpty();
        fakes.TraktList.Should().BeEmpty();
        fakes.State.Should().BeSameAs(MovieMirrorState.Empty);
    }

    [Fact]
    public async Task RunAsync_ReportsMoviesThatOnlyTraktHasOnceInOneMessage()
    {
        fakes.Watched = [1, 2, 3];
        fakes.TraktList = [4, 5];
        fakes.Wanted = [5];
        fakes.TraktRatings = [new(3, "Film 3", 7), new(6, "Film 6", 7)];
        await RunAsync();
        fakes.State.Missing.Should().BeEmpty("nothing is known without an export");
        await CreateService().ImportAsync(new([1], []), preview: false, CancellationToken.None);
        fakes.Diary = [Entry(2, null, 1)];

        (await RunAsync())!.Missing.Should().HaveCount(3);
        fakes.Messages.Should().BeEmpty();
        clock.Now += MovieMirrorService.MissingAge;
        clock.Now = clock.Now.AddHours(12);
        (await RunAsync())!.Reported.Should().Be(0, "it is midnight");
        clock.Now = clock.Now.AddHours(10);
        (await RunAsync())!.Reported.Should().Be(3);
        (await RunAsync())!.Reported.Should().Be(0);

        fakes.Messages.Should().Equal("Film 3 (obejrzany)\nFilm 6 (oceniony)\nFilm 4 (do obejrzenia)");
    }

    [Fact]
    public async Task RunAsync_DoesNotReportMoviesThatWereAddedInTime()
    {
        await CreateService().ImportAsync(new([1], []), preview: false, CancellationToken.None);
        fakes.Watched = [1, 2];
        await RunAsync();
        fakes.Diary = [Entry(2, 7, 1)];
        clock.Now += MovieMirrorService.MissingAge;

        (await RunAsync())!.Missing.Should().BeEmpty();
        fakes.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_CopiesOldRatingsButKeepsNewerOnes()
    {
        fakes.Diary = [Entry(1, 9, 1)];
        await RunAsync();
        fakes.TraktRatings = [new(2, "Film 2", 6)];
        fakes.Rated.Clear();
        LetterboxdExport export = new([1, 2, 3], [new(1, 5, null), new(2, 6, null), new(3, 7, null)]);

        (await CreateService().ImportAsync(export, preview: true, CancellationToken.None))
            .Should().BeEquivalentTo(new LetterboxdExportResult(2, 1, []));
        fakes.Rated.Should().BeEmpty();
        await CreateService().ImportAsync(export, preview: false, CancellationToken.None);

        fakes.Rated.Should().ContainSingle().Which.TmdbId.Should().Be(3);
        fakes.State.HasExport.Should().BeTrue();
    }

    [Fact]
    public async Task RunAsync_WhenTheDiaryFails_DoesNothing()
    {
        fakes.Diary = null;
        fakes.Wanted = [1];

        (await RunAsync()).Should().BeNull();
        fakes.TraktList.Should().BeEmpty();
    }

    private Task<MovieMirrorResult?> RunAsync(bool preview = false)
        => CreateService().RunAsync(preview, CancellationToken.None);

    private MovieMirrorService CreateService() => new(fakes, fakes, fakes, fakes, fakes, clock, fakes);

    private static DiaryEntry Entry(int tmdbId, int? rating, int daysAgo)
        => new($"{tmdbId}-{daysAgo}", tmdbId, new(2026, 12, 20), new(2026, 12, 30 - daysAgo, 12, 0, 0, TimeSpan.Zero), false)
        {
            Rating = rating
        };

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fakes : IMovieMirrorRepository, IDiaryEntryClient, ILetterboxdWatchlistClient,
        ITraktAccessTokenProvider, ITraktMovieMirrorClient, IPhoneNotifier
    {
        public MovieMirrorState State { get; private set; } = MovieMirrorState.Empty;

        public IReadOnlyList<DiaryEntry>? Diary { get; set; } = [];

        public HashSet<int> Wanted { get; set; } = [];

        public HashSet<int> TraktList { get; set; } = [];

        public HashSet<int> Watched { get; set; } = [];

        public List<RatedTraktMovie> TraktRatings { get; set; } = [];

        public List<MovieRating> Rated { get; } = [];

        public List<string> Messages { get; } = [];

        public int OtherItems { get; set; }

        public int? Limit { get; set; }

        public Task<MovieMirrorState> GetAsync(CancellationToken cancellationToken) => Task.FromResult(State);

        public Task SaveAsync(MovieMirrorState state, CancellationToken cancellationToken)
        {
            State = state;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DiaryEntry>?> GetEntriesAsync(CancellationToken cancellationToken)
            => Task.FromResult(Diary);

        public Task<IReadOnlyList<LetterboxdMovieDto>> GetMoviesAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<LetterboxdMovieDto>>(Wanted
                .Select(id => new LetterboxdMovieDto($"{id}", null, $"Film {id}", 2020, null))
                .ToArray());

        public Task<string> GetValidAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult("token");

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TraktLimits> GetLimitsAsync(string accessToken, CancellationToken cancellationToken)
            => Task.FromResult(new TraktLimits(false, Limit, null, null));

        public Task<IReadOnlyList<TraktMovie>> GetWatchedMovieTitlesAsync(
            string accessToken, CancellationToken cancellationToken) => Titles(Watched);

        public Task<IReadOnlyList<RatedTraktMovie>> GetMovieRatingsAsync(
            string accessToken, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<RatedTraktMovie>>(TraktRatings);

        public Task<IReadOnlyList<int>> RateMoviesAsync(
            string accessToken, IReadOnlyList<MovieRating> ratings, CancellationToken cancellationToken)
        {
            Rated.AddRange(ratings);
            return Task.FromResult<IReadOnlyList<int>>([]);
        }

        public Task<IReadOnlyList<TraktMovie>> GetWatchlistMoviesAsync(
            string accessToken, CancellationToken cancellationToken) => Titles(TraktList);

        public Task<int> CountOtherWatchlistItemsAsync(string accessToken, CancellationToken cancellationToken)
            => Task.FromResult(OtherItems);

        public Task AddToWatchlistAsync(
            string accessToken, IReadOnlyList<int> tmdbIds, CancellationToken cancellationToken)
        {
            TraktList.UnionWith(tmdbIds);
            return Task.CompletedTask;
        }

        public Task RemoveFromWatchlistAsync(
            string accessToken, IReadOnlyList<int> tmdbIds, CancellationToken cancellationToken)
        {
            TraktList.ExceptWith(tmdbIds);
            return Task.CompletedTask;
        }

        public Task<bool> SendAsync(string title, string message, CancellationToken cancellationToken, string? link = null)
        {
            Messages.Add(message);
            return Task.FromResult(true);
        }

        private static Task<IReadOnlyList<TraktMovie>> Titles(IEnumerable<int> ids)
            => Task.FromResult<IReadOnlyList<TraktMovie>>(
                ids.Select(id => new TraktMovie(id, $"Film {id}")).ToArray());
    }
}
