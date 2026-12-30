using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoReadyToWatchDocument
{
    public const string SingletonId = "ready_to_watch";
    public const string RatingRemindersId = "rating_reminders";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<string> Known { get; init; } = [];

    public IReadOnlyList<MongoReadyTitleDocument> Waiting { get; init; } = [];
}

public sealed class MongoReadyTitleDocument
{
    public string Key { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;
}

public sealed class MongoReadyToWatchRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IReadyToWatchRepository, IRatingReminderRepository
{
    private readonly IMongoCollection<MongoReadyToWatchDocument> collection =
        database.GetCollection<MongoReadyToWatchDocument>(options.Value.SettingsCollectionName);

    public Task<ReadyToWatchState?> GetAsync(CancellationToken cancellationToken)
        => GetAsync(MongoReadyToWatchDocument.SingletonId, cancellationToken);

    public Task SaveAsync(ReadyToWatchState state, CancellationToken cancellationToken)
        => SaveAsync(MongoReadyToWatchDocument.SingletonId, state, cancellationToken);

    Task<ReadyToWatchState?> IRatingReminderRepository.GetAsync(CancellationToken cancellationToken)
        => GetAsync(MongoReadyToWatchDocument.RatingRemindersId, cancellationToken);

    Task IRatingReminderRepository.SaveAsync(ReadyToWatchState state, CancellationToken cancellationToken)
        => SaveAsync(MongoReadyToWatchDocument.RatingRemindersId, state, cancellationToken);

    private async Task<ReadyToWatchState?> GetAsync(string id, CancellationToken cancellationToken)
    {
        MongoReadyToWatchDocument? document = await collection
            .Find(stored => stored.Id == id)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null
            ? null
            : new ReadyToWatchState(
                document.Known,
                document.Waiting.Select(title => new ReadyTitle(title.Key, title.Title)).ToArray());
    }

    private async Task SaveAsync(string id, ReadyToWatchState state, CancellationToken cancellationToken)
    {
        await collection.ReplaceOneAsync(
            stored => stored.Id == id,
            new MongoReadyToWatchDocument
            {
                Id = id,
                Known = state.Known.ToArray(),
                Waiting = state.Waiting
                    .Select(title => new MongoReadyTitleDocument { Key = title.Key, Title = title.Title })
                    .ToArray()
            },
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }
}
