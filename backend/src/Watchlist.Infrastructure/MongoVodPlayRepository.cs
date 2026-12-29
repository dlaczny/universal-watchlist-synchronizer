using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoVodPlayDocument
{
    [BsonId]
    public string Id { get; init; } = string.Empty;

    public string App { get; init; } = string.Empty;

    public string? Title { get; init; }

    public string? DisplayTitle { get; init; }

    public string? DisplaySubtitle { get; init; }

    public string? MediaId { get; init; }

    public string? Date { get; init; }

    public int? DurationSeconds { get; init; }

    public int PositionSeconds { get; init; }

    public int PlayedSeconds { get; init; }

    public DateTime WatchedAtUtc { get; init; }

    [BsonRepresentation(BsonType.String)]
    public VodPlayStatus Status { get; init; }

    public IReadOnlyList<MongoVodMatchDocument> Matches { get; init; } = [];
}

public sealed class MongoVodMatchDocument
{
    public bool IsSeries { get; init; }

    public int TmdbId { get; init; }

    public string Title { get; init; } = string.Empty;

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public string? EpisodeTitle { get; init; }

    public int? RuntimeMinutes { get; init; }
}

public sealed class MongoVodPlayRepository(IMongoDatabase database) : IVodPlayRepository
{
    private readonly IMongoCollection<MongoVodPlayDocument> collection =
        database.GetCollection<MongoVodPlayDocument>("vod_plays");

    public async Task<VodPlay?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        string key = id.ToString("N");
        MongoVodPlayDocument? document = await collection
            .Find(stored => stored.Id == key)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : ToPlay(document);
    }

    public async Task SaveAsync(VodPlay play, CancellationToken cancellationToken)
    {
        MongoVodPlayDocument document = ToDocument(play);
        await collection.ReplaceOneAsync(
            stored => stored.Id == document.Id,
            document,
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }

    public async Task<IReadOnlyList<VodPlay>> GetRecentAsync(int limit, CancellationToken cancellationToken)
    {
        List<MongoVodPlayDocument> documents = await collection
            .Find(FilterDefinition<MongoVodPlayDocument>.Empty)
            .SortByDescending(stored => stored.WatchedAtUtc)
            .Limit(limit)
            .ToListAsync(cancellationToken);
        return documents.Select(ToPlay).ToArray();
    }

    private static MongoVodPlayDocument ToDocument(VodPlay play)
    {
        VodPlayReport report = play.Report;
        return new MongoVodPlayDocument
        {
            Id = report.Id.ToString("N"),
            App = report.App,
            Title = report.Title,
            DisplayTitle = report.DisplayTitle,
            DisplaySubtitle = report.DisplaySubtitle,
            MediaId = report.MediaId,
            Date = report.Date,
            DurationSeconds = report.DurationSeconds,
            PositionSeconds = report.PositionSeconds,
            PlayedSeconds = report.PlayedSeconds,
            WatchedAtUtc = report.WatchedAt.UtcDateTime,
            Status = play.Status,
            Matches = play.Matches
                .Select(match => new MongoVodMatchDocument
                {
                    IsSeries = match.IsSeries,
                    TmdbId = match.TmdbId,
                    Title = match.Title,
                    SeasonNumber = match.SeasonNumber,
                    EpisodeNumber = match.EpisodeNumber,
                    EpisodeTitle = match.EpisodeTitle,
                    RuntimeMinutes = match.RuntimeMinutes
                })
                .ToArray()
        };
    }

    private static VodPlay ToPlay(MongoVodPlayDocument document)
    {
        return new VodPlay(
            new VodPlayReport(
                Guid.ParseExact(document.Id, "N"),
                document.App,
                document.Title,
                document.DisplayTitle,
                document.DisplaySubtitle,
                document.MediaId,
                document.Date,
                document.DurationSeconds,
                document.PositionSeconds,
                document.PlayedSeconds,
                new DateTimeOffset(DateTime.SpecifyKind(document.WatchedAtUtc, DateTimeKind.Utc))),
            document.Status,
            document.Matches
                .Select(match => new VodMatch(
                    match.IsSeries,
                    match.TmdbId,
                    match.Title,
                    match.SeasonNumber,
                    match.EpisodeNumber,
                    match.EpisodeTitle,
                    match.RuntimeMinutes))
                .ToArray());
    }
}
