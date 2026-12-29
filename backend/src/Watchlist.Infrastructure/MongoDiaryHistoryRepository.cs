using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoDiaryHistoryDocument
{
    public const string SingletonId = "diary_history";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<string> Handled { get; init; } = [];
}

public sealed class MongoDiaryHistoryRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IDiaryHistoryRepository
{
    private readonly IMongoCollection<MongoDiaryHistoryDocument> collection =
        database.GetCollection<MongoDiaryHistoryDocument>(options.Value.SettingsCollectionName);

    public async Task<IReadOnlySet<string>> GetHandledAsync(CancellationToken cancellationToken)
    {
        MongoDiaryHistoryDocument? document = await collection
            .Find(stored => stored.Id == MongoDiaryHistoryDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return (document?.Handled ?? []).ToHashSet();
    }

    public async Task AddHandledAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        await collection.UpdateOneAsync(
            stored => stored.Id == MongoDiaryHistoryDocument.SingletonId,
            Builders<MongoDiaryHistoryDocument>.Update.AddToSetEach(stored => stored.Handled, ids),
            new UpdateOptions { IsUpsert = true },
            cancellationToken);
    }
}
