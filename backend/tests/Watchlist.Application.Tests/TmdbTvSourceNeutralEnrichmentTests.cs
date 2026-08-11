using FluentAssertions;
using Watchlist.Application;

namespace Watchlist.Application.Tests;

public sealed class TmdbTvSourceNeutralEnrichmentTests
{
    [Fact]
    public async Task EnrichV3Async_UsesPositiveTmdbIdentityWithoutTraktIdentity()
    {
        DateTimeOffset now = new(2026, 8, 5, 12, 0, 0, TimeSpan.Zero);
        FakeClient client = new(now);
        TmdbTvEnrichmentService service = new(
            client,
            new TmdbEnrichmentSettings(
                "PL",
                [10],
                TimeSpan.FromHours(12),
                TimeSpan.FromHours(12)));

        TmdbTvEnrichmentResult result = await service.EnrichV3Async(
            tmdbId: 123,
            previous: null,
            now,
            CancellationToken.None);

        result.TmdbId.Should().Be(123);
        result.TvdbId.Should().Be(789);
        result.ScheduleComplete.Should().BeTrue();
        result.Seasons.Should().ContainSingle().Which.SeasonNumber.Should().Be(1);
        result.Errors.Should().BeEmpty();
    }

    private sealed class FakeClient(DateTimeOffset now) : ITmdbTvMetadataClient
    {
        public Task<TmdbTvMetadataDto> GetTvMetadataAsync(
            int tmdbId,
            CancellationToken cancellationToken) => Task.FromResult(new TmdbTvMetadataDto(
                tmdbId,
                "Synthetic",
                "Synthetic",
                null,
                "2026-01-01",
                "Returning Series",
                null,
                null,
                null,
                null,
                [],
                "en",
                null,
                null,
                new TmdbTvExternalIdsDto("tt1234567", 789),
                [new TmdbTvSeasonSummaryDto(1001, 1)]));

        public Task<TmdbTvProviderDataDto> GetTvProvidersAsync(
            int tmdbId,
            CancellationToken cancellationToken) => Task.FromResult(Providers());

        public Task<TmdbTvProviderDataDto> GetSeasonProvidersAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken) => Task.FromResult(Providers());

        public Task<TmdbTvSeasonDto> GetSeasonAsync(
            int tmdbId,
            int seasonNumber,
            CancellationToken cancellationToken) => Task.FromResult(new TmdbTvSeasonDto(
                1001,
                seasonNumber,
                [new TmdbTvEpisodeDto(2001, seasonNumber, 1, null, new DateOnly(2026, 1, 1))]));

        public Task<TmdbWatchProviderCatalogDto> GetProviderCatalogAsync(
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TmdbWatchProviderRegionsDto> GetProviderRegionsAsync(
            CancellationToken cancellationToken) => throw new NotSupportedException();

        private TmdbTvProviderDataDto Providers() => new(
            "PL",
            TmdbProviderRegionPresence.Present,
            now,
            null,
            []);
    }
}
