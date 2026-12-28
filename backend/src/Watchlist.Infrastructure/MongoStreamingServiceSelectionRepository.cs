using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoStreamingServiceSelectionDocument
{
    public const string SingletonId = "streaming_services";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<int> ProviderIds { get; init; } = [];
}

public sealed class MongoStreamingServiceSelectionRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IStreamingServiceSelectionRepository
{
    private readonly IMongoCollection<MongoStreamingServiceSelectionDocument> collection =
        database.GetCollection<MongoStreamingServiceSelectionDocument>(options.Value.SettingsCollectionName);

    public async Task<IReadOnlyList<int>?> GetAsync(CancellationToken cancellationToken)
    {
        MongoStreamingServiceSelectionDocument? document = await collection
            .Find(stored => stored.Id == MongoStreamingServiceSelectionDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return document?.ProviderIds;
    }

    public async Task SaveAsync(IReadOnlyList<int> providerIds, CancellationToken cancellationToken)
    {
        await collection.ReplaceOneAsync(
            stored => stored.Id == MongoStreamingServiceSelectionDocument.SingletonId,
            new MongoStreamingServiceSelectionDocument { ProviderIds = providerIds.ToArray() },
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }
}
