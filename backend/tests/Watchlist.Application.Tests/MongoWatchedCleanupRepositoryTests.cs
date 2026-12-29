using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class MongoWatchedCleanupRepositoryTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly string databaseName = $"watchlist_test_{Guid.NewGuid():N}";
    private readonly MongoClient client = new("mongodb://localhost:27017");

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => client.DropDatabaseAsync(databaseName);

    [Fact]
    public async Task State_IsStoredWithoutTouchingKeptTitles()
    {
        MongoWatchedCleanupRepository repository = new(
            client.GetDatabase(databaseName),
            Options.Create(new MongoDbOptions { DatabaseName = databaseName }));
        (await repository.GetAsync(CancellationToken.None)).Should().BeEquivalentTo(WatchedCleanupState.Empty);
        (await repository.GetKeptAsync(CancellationToken.None)).Should().BeEmpty();
        WatchedCleanupState state = new(
            [new ScheduledRemoval("movie:1", "One", 5, Now), new ScheduledRemoval("season:2:1", "Two", 6, null)],
            [new RemovedTitle("movie:3", "Three", 7, Now)],
            [new WatchedMovie(4, Now)],
            new Dictionary<string, DateTimeOffset> { ["movie:5"] = Now });

        await repository.SetKeptAsync("movie:1", true, CancellationToken.None);
        await repository.SetKeptAsync("movie:1", true, CancellationToken.None);
        await repository.SetKeptAsync("series:2", true, CancellationToken.None);
        await repository.SaveAsync(state, CancellationToken.None);
        await repository.SetKeptAsync("series:2", false, CancellationToken.None);

        (await repository.GetAsync(CancellationToken.None)).Should().BeEquivalentTo(state);
        (await repository.GetKeptAsync(CancellationToken.None)).Should().Equal("movie:1");
    }
}
