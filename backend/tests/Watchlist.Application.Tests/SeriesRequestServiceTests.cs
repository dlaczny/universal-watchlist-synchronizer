using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class SeriesRequestServiceTests
{
    [Theory]
    [InlineData(new int[0], 1)]
    [InlineData(new[] { 1 }, 2)]
    [InlineData(new[] { 1, 3 }, 4)]
    [InlineData(new[] { 4 }, 2020)]
    [InlineData(new[] { 2020 }, 2021)]
    public async Task RequestSeasonAsync_AllowsOneSeasonAhead(int[] watchedSeasons, int maxSeason)
    {
        FakeClient client = new();
        SeriesRequestService service = new(
            client,
            new StubShows(CreateShow([1, 2, 3, 4, 2020], watchedSeasons)),
            new RecentlyWatchedEpisodes(TimeProvider.System));

        (await service.RequestSeasonAsync(new(5, maxSeason + 1), CancellationToken.None))
            .Should().Be(SeriesDownloadResult.TooFarAhead);
        client.Requested.Should().BeEmpty();
        (await service.RequestSeasonAsync(new(5, maxSeason), CancellationToken.None))
            .Should().Be(SeriesDownloadResult.Added);
        client.Requested.Should().Equal(maxSeason);
        (await service.PreviewAsync(5, CancellationToken.None)).Preview!.MaxSeason.Should().Be(maxSeason);
    }

    [Fact]
    public async Task RequestSeasonAsync_WhenSeriesIsNotOnTheList_AllowsTheFirstSeason()
    {
        SeriesRequestService service = new(
            new FakeClient(),
            new StubShows(CreateShow([1, 2], [1])),
            new RecentlyWatchedEpisodes(TimeProvider.System));

        (await service.RequestSeasonAsync(new(6, 1), CancellationToken.None)).Should().Be(SeriesDownloadResult.Added);
        (await service.RequestSeasonAsync(new(6, 2), CancellationToken.None))
            .Should().Be(SeriesDownloadResult.TooFarAhead);
    }

    private static TvShow CreateShow(int[] seasons, int[] watchedSeasons)
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        TvProviderAvailability availability = TvProviderAvailability.Unknown("PL");
        TvSeasonProgress[] progress = seasons.Select(season =>
        {
            bool watched = watchedSeasons.Contains(season);
            return new TvSeasonProgress(season, 1, watched ? 1 : 0, true, availability,
                [TvEpisodeProgress.CreateV3(season, season, 1, "Episode", now, watched, watched ? now : null)]);
        }).ToArray();
        return TvShow.CreateV3(
            5, null, null, TvIdentityStatus.Verified, "Show", 2020, null, null, null, "returning_series",
            new TvSourceMembership(true, false), seasons.Length, watchedSeasons.Length, null, null,
            progress, availability, TvLifecycleState.Active, null, 1, 0, now, now, now, "generation");
    }

    private sealed class FakeClient : ISeriesDownloadClient
    {
        public List<int> Requested { get; } = [];

        public Task<SeriesDownloadPreviewResult> PreviewAsync(int tmdbId, CancellationToken cancellationToken)
        {
            return Task.FromResult(new SeriesDownloadPreviewResult(
                new SeriesDownloadPreview(tmdbId, 1, "Show", 2020, true, "Any", "/tv", []), null));
        }

        public Task<SeriesDownloadResult> RequestSeasonAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken)
        {
            Requested.Add(seasonNumber);
            return Task.FromResult(SeriesDownloadResult.Added);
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
            throw new NotSupportedException();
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
}
