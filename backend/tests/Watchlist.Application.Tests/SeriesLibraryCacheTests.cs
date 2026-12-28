using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class SeriesLibraryCacheTests
{
    [Fact]
    public async Task GetAsync_CachesAndKeepsTheLastLibraryWhenPlexFails()
    {
        ManualTimeProvider time = new();
        StubClient client = new();
        using SeriesLibraryCache cache = new(() => client, time, NullLogger<SeriesLibraryCache>.Instance);

        SeriesLibrary first = await cache.GetAsync(CancellationToken.None);
        await cache.GetAsync(CancellationToken.None);
        client.Calls.Should().Be(1);

        client.Fails = true;
        time.Now += TimeSpan.FromMinutes(11);
        (await cache.GetAsync(CancellationToken.None)).Should().BeSameAs(first);
        await cache.GetAsync(CancellationToken.None);
        client.Calls.Should().Be(2);
    }

    private sealed class StubClient : ISeriesLibraryClient
    {
        public int Calls { get; private set; }

        public bool Fails { get; set; }

        public Task<SeriesLibrary> GetSeriesAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Fails
                ? Task.FromException<SeriesLibrary>(new PlexUnavailableException("offline"))
                : Task.FromResult(new SeriesLibrary("server", new Dictionary<LibraryEpisode, LibraryItem>()));
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddYears(50);

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
