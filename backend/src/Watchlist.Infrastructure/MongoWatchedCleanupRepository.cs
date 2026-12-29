using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoWatchedCleanupDocument
{
    public const string SingletonId = "watched_cleanup";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<MongoCleanupTitleDocument> Scheduled { get; init; } = [];

    public IReadOnlyList<MongoCleanupTitleDocument> Removed { get; init; } = [];

    public IReadOnlyList<MongoCleanupTitleDocument> HardToReplace { get; init; } = [];

    public IReadOnlyList<MongoDiaryMovieDocument> Diary { get; init; } = [];
}

public sealed class MongoCleanupTitleDocument
{
    public string Key { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public long Bytes { get; init; }

    public DateTime? AtUtc { get; init; }

    public DateTime? DueAtUtc { get; init; }
}

public sealed class MongoDiaryMovieDocument
{
    public int TmdbId { get; init; }

    public DateTime WatchedAtUtc { get; init; }
}

/// <summary>A separate document, so a press of "Keep" is never lost while a run saves its state.</summary>
public sealed class MongoKeptTitlesDocument
{
    public const string SingletonId = "kept_titles";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<string> Keys { get; init; } = [];
}

public sealed class MongoRemovalRequestsDocument
{
    public const string SingletonId = "removal_requests";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<MongoCleanupTitleDocument> Titles { get; init; } = [];
}

public sealed class MongoWatchedCleanupRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IWatchedCleanupRepository, IRemovalRequestRepository
{
    private readonly IMongoCollection<MongoRemovalRequestsDocument> requests =
        database.GetCollection<MongoRemovalRequestsDocument>(options.Value.SettingsCollectionName);

    private readonly IMongoCollection<MongoWatchedCleanupDocument> states =
        database.GetCollection<MongoWatchedCleanupDocument>(options.Value.SettingsCollectionName);

    private readonly IMongoCollection<MongoKeptTitlesDocument> keptTitles =
        database.GetCollection<MongoKeptTitlesDocument>(options.Value.SettingsCollectionName);

    public async Task<WatchedCleanupState> GetAsync(CancellationToken cancellationToken)
    {
        MongoWatchedCleanupDocument? document = await states
            .Find(stored => stored.Id == MongoWatchedCleanupDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null
            ? WatchedCleanupState.Empty
            : new WatchedCleanupState(
                document.Scheduled
                    .Select(title => new ScheduledRemoval(
                        title.Key,
                        title.Title,
                        title.Bytes,
                        ToOffset(title.DueAtUtc ?? DateTime.MinValue),
                        title.AtUtc is DateTime noticedAt ? ToOffset(noticedAt) : null))
                    .ToArray(),
                document.Removed
                    .Select(title => new RemovedTitle(title.Key, title.Title, title.Bytes, ToOffset(title.AtUtc!.Value)))
                    .ToArray(),
                document.Diary
                    .Select(movie => new WatchedMovie(movie.TmdbId, ToOffset(movie.WatchedAtUtc)))
                    .ToArray(),
                document.HardToReplace.ToDictionary(title => title.Key, title => ToOffset(title.AtUtc!.Value)));
    }

    public async Task SaveAsync(WatchedCleanupState state, CancellationToken cancellationToken)
    {
        await states.ReplaceOneAsync(
            stored => stored.Id == MongoWatchedCleanupDocument.SingletonId,
            new MongoWatchedCleanupDocument
            {
                Scheduled = state.Scheduled
                    .Select(title => ToDocument(title.Key, title.Title, title.Bytes, title.NoticedAt, title.DueAt))
                    .ToArray(),
                Removed = state.Removed
                    .Select(title => ToDocument(title.Key, title.Title, title.Bytes, title.RemovedAt))
                    .ToArray(),
                HardToReplace = state.HardToReplace
                    .Select(entry => ToDocument(entry.Key, string.Empty, 0, entry.Value))
                    .ToArray(),
                Diary = state.Diary
                    .Select(movie => new MongoDiaryMovieDocument
                    {
                        TmdbId = movie.TmdbId,
                        WatchedAtUtc = movie.WatchedAt.UtcDateTime
                    })
                    .ToArray()
            },
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }

    public async Task<IReadOnlySet<string>> GetKeptAsync(CancellationToken cancellationToken)
    {
        MongoKeptTitlesDocument? document = await keptTitles
            .Find(stored => stored.Id == MongoKeptTitlesDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return (document?.Keys ?? []).ToHashSet();
    }

    public async Task SetKeptAsync(string keepKey, bool kept, CancellationToken cancellationToken)
    {
        UpdateDefinitionBuilder<MongoKeptTitlesDocument> update = Builders<MongoKeptTitlesDocument>.Update;
        await keptTitles.UpdateOneAsync(
            stored => stored.Id == MongoKeptTitlesDocument.SingletonId,
            kept ? update.AddToSet(stored => stored.Keys, keepKey) : update.Pull(stored => stored.Keys, keepKey),
            new UpdateOptions { IsUpsert = true },
            cancellationToken);
    }

    public async Task<IReadOnlyList<RemovalRequest>> GetRequestsAsync(CancellationToken cancellationToken)
    {
        MongoRemovalRequestsDocument? document = await requests
            .Find(stored => stored.Id == MongoRemovalRequestsDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return (document?.Titles ?? [])
            .Select(title => new RemovalRequest(title.Key, title.Title, title.Bytes, ToOffset(title.AtUtc!.Value)))
            .ToArray();
    }

    public async Task AddRequestsAsync(IReadOnlyList<RemovalRequest> added, CancellationToken cancellationToken)
    {
        await RemoveRequestsAsync(added.Select(request => request.Key).ToArray(), cancellationToken);
        await requests.UpdateOneAsync(
            stored => stored.Id == MongoRemovalRequestsDocument.SingletonId,
            Builders<MongoRemovalRequestsDocument>.Update.PushEach(
                stored => stored.Titles,
                added.Select(request => ToDocument(request.Key, request.Title, request.Bytes, request.RequestedAt))),
            new UpdateOptions { IsUpsert = true },
            cancellationToken);
    }

    public async Task RemoveRequestsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        await requests.UpdateOneAsync(
            stored => stored.Id == MongoRemovalRequestsDocument.SingletonId,
            Builders<MongoRemovalRequestsDocument>.Update.PullFilter(
                stored => stored.Titles,
                title => keys.Contains(title.Key)),
            cancellationToken: cancellationToken);
    }

    private static MongoCleanupTitleDocument ToDocument(
        string key,
        string title,
        long bytes,
        DateTimeOffset? at,
        DateTimeOffset? dueAt = null)
    {
        return new MongoCleanupTitleDocument
        {
            Key = key,
            Title = title,
            Bytes = bytes,
            AtUtc = at?.UtcDateTime,
            DueAtUtc = dueAt?.UtcDateTime
        };
    }

    private static DateTimeOffset ToOffset(DateTime utc)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }
}
