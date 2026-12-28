using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoSeasonAutomationDocument
{
    public const string SingletonId = "season_automation";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public IReadOnlyList<int> SeenSeries { get; init; } = [];

    public IReadOnlyList<MongoFollowedSeriesDocument> Followed { get; init; } = [];
}

public sealed class MongoFollowedSeriesDocument
{
    public int TmdbId { get; init; }

    public DateTime AddedAtUtc { get; init; }

    public IReadOnlyList<MongoRequestedSeasonDocument> Seasons { get; init; } = [];
}

public sealed class MongoRequestedSeasonDocument
{
    public int SeasonNumber { get; init; }

    public DateTime RequestedAtUtc { get; init; }

    public string Result { get; init; } = string.Empty;
}

public sealed class MongoSeasonAutomationRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : ISeasonAutomationRepository
{
    private readonly IMongoCollection<MongoSeasonAutomationDocument> collection =
        database.GetCollection<MongoSeasonAutomationDocument>(options.Value.SettingsCollectionName);

    public async Task<SeasonAutomationState?> GetAsync(CancellationToken cancellationToken)
    {
        MongoSeasonAutomationDocument? document = await collection
            .Find(stored => stored.Id == MongoSeasonAutomationDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null
            ? null
            : new SeasonAutomationState(
                document.SeenSeries,
                document.Followed.Select(series => new FollowedSeries(
                    series.TmdbId,
                    ToOffset(series.AddedAtUtc),
                    series.Seasons.Select(season => new RequestedSeason(
                        season.SeasonNumber,
                        ToOffset(season.RequestedAtUtc),
                        Enum.Parse<SeriesDownloadResult>(season.Result))).ToArray())).ToArray());
    }

    public async Task SaveAsync(SeasonAutomationState state, CancellationToken cancellationToken)
    {
        await collection.ReplaceOneAsync(
            stored => stored.Id == MongoSeasonAutomationDocument.SingletonId,
            new MongoSeasonAutomationDocument
            {
                SeenSeries = state.SeenSeries.ToArray(),
                Followed = state.Followed.Select(series => new MongoFollowedSeriesDocument
                {
                    TmdbId = series.TmdbId,
                    AddedAtUtc = series.AddedAt.UtcDateTime,
                    Seasons = series.Seasons.Select(season => new MongoRequestedSeasonDocument
                    {
                        SeasonNumber = season.SeasonNumber,
                        RequestedAtUtc = season.RequestedAt.UtcDateTime,
                        Result = season.Result.ToString()
                    }).ToArray()
                }).ToArray()
            },
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }

    private static DateTimeOffset ToOffset(DateTime utc)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }
}
