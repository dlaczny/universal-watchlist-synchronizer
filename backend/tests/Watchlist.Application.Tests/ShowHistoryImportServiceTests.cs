using FluentAssertions;
using Watchlist.Application;

namespace Watchlist.Application.Tests;

public sealed class ShowHistoryImportServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Then = new(2014, 8, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ImportAsync_PreviewSavesNothing()
    {
        FakeTrakt trakt = new();

        ShowImportResult result = (await ImportAsync(trakt, true, new PastShow(1, [new(1, 1, null, Then)]))).Single();

        result.Status.Should().Be(ShowImportStatus.Abandoned);
        result.Added.Should().Be(3);
        result.Unwatched.Should().Equal("2x1", "2x2");
        trakt.Log.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_AbandonsUnfinishedSeriesBeforeAndAfterSaving()
    {
        FakeTrakt trakt = new() { PlaysRestoreSeries = true };

        await ImportAsync(trakt, false, new PastShow(1, [new(1, 1, null, Then)]));

        trakt.Log.Should().Equal("drop 100", "add 1x1 1x2 1x3", "drop 100");
    }

    [Fact]
    public async Task ImportAsync_CompletesSeriesCountedWithoutSeasons()
    {
        FakeTrakt trakt = new();

        ShowImportResult result = (await ImportAsync(trakt, false, new PastShow(1, [new(null, 1, 5, Then)]))).Single();

        result.Status.Should().Be(ShowImportStatus.Completed);
        trakt.Log.Should().Equal("add 1x1 1x2 1x3 2x1 2x2");
    }

    [Fact]
    public async Task ImportAsync_LeavesKnownEpisodesAndTheirSeriesAlone()
    {
        FakeTrakt trakt = new() { Watched = [new(1, 1, Then), new(1, 2, Then), new(1, 3, Then)] };

        IReadOnlyList<ShowImportResult> results = await ImportAsync(
            trakt,
            false,
            new PastShow(1, [new(1, 1, null, Then)], true),
            new PastShow(2, [new(1, 1, null, Then)]));

        results.Select(result => result.Status).Should().Equal(
            ShowImportStatus.AlreadySaved,
            ShowImportStatus.UnknownToTrakt);
        trakt.Log.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_AbandonsSeriesWithoutWatchedEpisodes()
    {
        FakeTrakt trakt = new();

        await ImportAsync(trakt, false, new PastShow(1, [], true));

        trakt.Log.Should().Equal("drop 100");
    }

    [Fact]
    public async Task ImportAsync_CountsEpisodesThatTraktDoesNotHave()
    {
        ShowImportResult result = (await ImportAsync(
            new FakeTrakt(),
            true,
            new PastShow(1, [new(2, 1, 4, Then)], true))).Single();

        result.Added.Should().Be(2);
        result.Missing.Should().Be(2);
    }

    private static Task<IReadOnlyList<ShowImportResult>> ImportAsync(
        FakeTrakt trakt,
        bool preview,
        params PastShow[] shows)
    {
        return new ShowHistoryImportService(trakt, trakt, trakt, trakt, new FixedTime())
            .ImportAsync(shows, preview, CancellationToken.None);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Knows one series with two seasons, a special, and an episode that has not aired.</summary>
    private sealed class FakeTrakt : ITraktAccessTokenProvider, ITraktShowImportClient, ITraktProgressClient,
        ITraktHistoryClient
    {
        private readonly HashSet<long> dropped = [];

        public List<string> Log { get; } = [];

        public bool PlaysRestoreSeries { get; init; }

        public IReadOnlyList<TraktWatchedEpisode> Watched { get; init; } = [];

        public Task<string> GetValidAccessTokenAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult("token");
        }

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<TraktShowSchedule?> FindShowAsync(
            string accessToken,
            int tmdbId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(tmdbId != 1 ? null : new TraktShowSchedule(100, "Series",
            [
                Episode(0, 1), Episode(1, 1), Episode(1, 2), Episode(1, 3), Episode(2, 1), Episode(2, 2),
                Episode(2, 3) with { FirstAired = Now.AddDays(1) }
            ]));
        }

        public Task<IReadOnlySet<long>> GetDroppedShowsAsync(string accessToken, CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<long>>(dropped.ToHashSet());
        }

        public Task DropShowsAsync(
            string accessToken,
            IReadOnlyCollection<long> traktIds,
            CancellationToken cancellationToken)
        {
            dropped.UnionWith(traktIds);
            Log.Add($"drop {string.Join(' ', traktIds)}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TraktWatchedShow>> GetWatchedShowsAsync(
            string accessToken,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<TraktWatchedShow>>(
                Watched.Count == 0 ? [] : [new TraktWatchedShow(new TraktShowIds(100, null, 1, null), Watched)]);
        }

        public Task<IReadOnlyList<TraktUpNextShow>> GetUpNextAsync(
            string accessToken,
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task AddEpisodesAsync(
            string accessToken,
            IReadOnlyDictionary<LibraryEpisode, DateTimeOffset> episodes,
            CancellationToken cancellationToken)
        {
            Log.Add("add " + string.Join(' ', episodes.Keys.Select(key => $"{key.SeasonNumber}x{key.EpisodeNumber}")));
            if (PlaysRestoreSeries)
            {
                dropped.Clear();
            }

            return Task.CompletedTask;
        }

        public Task RemoveEpisodesAsync(
            string accessToken,
            IReadOnlyCollection<LibraryEpisode> episodes,
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        private static TraktSeasonEpisode Episode(int season, int number)
        {
            return new TraktSeasonEpisode(season * 100 + number, null, season, number, null, Then);
        }
    }
}
