using FluentAssertions;
using MongoDB.Driver;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class MongoVodPlayRepositoryTests : IAsyncLifetime
{
    private readonly string databaseName = $"watchlist_test_{Guid.NewGuid():N}";
    private readonly MongoClient client = new("mongodb://localhost:27017");

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => client.DropDatabaseAsync(databaseName);

    [Fact]
    public async Task Plays_AreStoredOnceAndReadNewestFirst()
    {
        MongoVodPlayRepository repository = new(client.GetDatabase(databaseName));
        VodPlay older = Play(new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero));
        VodPlay newer = Play(older.Report.WatchedAt.AddHours(1));

        await repository.SaveAsync(older, CancellationToken.None);
        await repository.SaveAsync(newer, CancellationToken.None);
        await repository.SaveAsync(older, CancellationToken.None);

        (await repository.GetAsync(older.Report.Id, CancellationToken.None)).Should().BeEquivalentTo(older);
        (await repository.GetAsync(Guid.NewGuid(), CancellationToken.None)).Should().BeNull();
        (await repository.GetRecentAsync(10, CancellationToken.None))
            .Should().BeEquivalentTo([newer, older], options => options.WithStrictOrdering());
        (await repository.GetRecentAsync(1, CancellationToken.None)).Should().ContainSingle();
    }

    private static VodPlay Play(DateTimeOffset watchedAt)
    {
        return new VodPlay(
            new VodPlayReport(
                Guid.NewGuid(), VodPlayRecognizer.HboMax, "Scion", "Scion", "The Rehearsal", null, null, 1700, 1650, 1600, watchedAt),
            VodPlayStatus.Certain,
            [new VodMatch(true, 204284, "The Rehearsal", 1, 2, "Scion", 28)]);
    }
}
