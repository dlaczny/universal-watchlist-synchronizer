using FluentAssertions;
using Watchlist.Application;

namespace Watchlist.Application.Tests;

public sealed class DiaryHistoryServiceTests
{
    private readonly FakeTrakt trakt = new();
    private readonly FakeDiary diary = new();

    [Fact]
    public async Task SaveNewEntriesAsync_SavesEachEntryOnce()
    {
        diary.Entries =
        [
            new("2", 70, new(2026, 12, 27), DateTimeOffset.Parse("2026-12-27T22:12:42Z"), false),
            new("1", 71, new(2026, 12, 5), DateTimeOffset.Parse("2026-12-09T10:00:00Z"), false)
        ];

        (await CreateService().SaveNewEntriesAsync(CancellationToken.None))
            .Should().Equal(MoviePlayResult.Saved, MoviePlayResult.Saved);
        // A restart forgets what this process saved, and the user removed the plays from Trakt.
        trakt.Known.Clear();
        (await CreateService().SaveNewEntriesAsync(CancellationToken.None)).Should().BeEmpty();

        // The first entry was added on the day, 23:12 in Warsaw. The other one gets the usual time.
        trakt.Added.Should().Equal(
            new MoviePlay(71, DateTimeOffset.Parse("2026-12-05T19:00:00Z"), true),
            new MoviePlay(70, DateTimeOffset.Parse("2026-12-27T22:12:42Z"), true));
    }

    [Fact]
    public async Task SaveNewEntriesAsync_SkipsPlaysThatTraktHas()
    {
        trakt.Known[70] = DateTimeOffset.Parse("2026-12-20T20:00:00Z");
        trakt.Known[71] = DateTimeOffset.Parse("2026-12-26T01:00:00Z");
        trakt.Known[72] = DateTimeOffset.Parse("2026-11-01T20:00:00Z");
        diary.Entries =
        [
            new("1", 70, new(2026, 12, 27), null, false),
            new("2", 71, new(2026, 12, 27), null, true),
            new("3", 72, new(2026, 12, 27), null, true)
        ];

        (await CreateService().SaveNewEntriesAsync(CancellationToken.None)).Should().Equal(
            MoviePlayResult.AlreadySaved, MoviePlayResult.AlreadySaved, MoviePlayResult.Saved);

        trakt.Added.Should().ContainSingle().Which.TmdbId.Should().Be(72);
    }

    [Fact]
    public async Task SaveNewEntriesAsync_TriesUnknownMoviesAgain()
    {
        trakt.Unknown.Add(70);
        diary.Entries = [new("1", 70, new(2026, 12, 27), null, false)];
        DiaryHistoryService service = CreateService();

        (await service.SaveNewEntriesAsync(CancellationToken.None)).Should().Equal(MoviePlayResult.UnknownToTrakt);
        trakt.Unknown.Clear();
        (await service.SaveNewEntriesAsync(CancellationToken.None)).Should().Equal(MoviePlayResult.Saved);
    }

    [Fact]
    public async Task SaveNewEntriesAsync_WhenASourceFails_SavesNothing()
    {
        (await CreateService().SaveNewEntriesAsync(CancellationToken.None)).Should().BeNull();
        diary.Entries = [new("1", 70, new(2026, 12, 27), null, false)];
        trakt.Fails = true;

        await CreateService().Invoking(service => service.SaveNewEntriesAsync(CancellationToken.None))
            .Should().ThrowAsync<TraktUnavailableException>();

        trakt.Added.Should().BeEmpty();
        diary.Handled.Should().BeEmpty();
    }

    [Fact]
    public async Task MovieHistory_RemembersPlaysThatTraktDoesNotShowYet()
    {
        MovieHistoryService service = new(trakt, trakt);
        DateTimeOffset time = DateTimeOffset.Parse("2026-12-27T20:00:00Z");

        await service.SaveAsync([new(70, time)], CancellationToken.None);
        trakt.Known.Clear();

        (await service.SaveAsync([new(70, time.AddHours(-30)), new(70, time.AddDays(3))], CancellationToken.None))
            .Should().Equal(MoviePlayResult.AlreadySaved, MoviePlayResult.Saved);
    }

    private DiaryHistoryService CreateService()
    {
        return new DiaryHistoryService(diary, diary, new MovieHistoryService(trakt, trakt), new WarsawTime());
    }

    private sealed class FakeDiary : IDiaryEntryClient, IDiaryHistoryRepository
    {
        public IReadOnlyList<DiaryEntry>? Entries { get; set; }

        public HashSet<string> Handled { get; } = [];

        public Task<IReadOnlyList<DiaryEntry>?> GetEntriesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(Entries);
        }

        public Task<IReadOnlySet<string>> GetHandledAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<string>>(Handled);
        }

        public Task AddHandledAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
        {
            Handled.UnionWith(ids);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTrakt : ITraktMovieHistoryClient, ITraktAccessTokenProvider
    {
        public Dictionary<int, DateTimeOffset> Known { get; } = [];

        public HashSet<int> Unknown { get; } = [];

        public List<MoviePlay> Added { get; } = [];

        public bool Fails { get; set; }

        public Task<IReadOnlyDictionary<int, DateTimeOffset>> GetWatchedMoviesAsync(
            string accessToken,
            CancellationToken cancellationToken)
        {
            return Fails
                ? throw new TraktUnavailableException()
                : Task.FromResult<IReadOnlyDictionary<int, DateTimeOffset>>(new Dictionary<int, DateTimeOffset>(Known));
        }

        public Task<bool> AddMovieAsync(string accessToken, MoviePlay play, CancellationToken cancellationToken)
        {
            if (Unknown.Contains(play.TmdbId))
            {
                return Task.FromResult(false);
            }

            Added.Add(play);
            Known[play.TmdbId] = play.WatchedAt;
            return Task.FromResult(true);
        }

        public Task<string> GetValidAccessTokenAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult("token");
        }

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class WarsawTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    }
}
