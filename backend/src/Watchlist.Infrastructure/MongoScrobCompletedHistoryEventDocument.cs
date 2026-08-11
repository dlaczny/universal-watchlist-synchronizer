using MongoDB.Bson.Serialization.Attributes;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed record MongoScrobCompletedHistoryEventDocument
{
    [BsonElement("sourceEventId")]
    public int SourceEventId { get; init; }

    [BsonElement("tmdbId")]
    public int TmdbId { get; init; }

    [BsonElement("seasonNumber")]
    public int SeasonNumber { get; init; }

    [BsonElement("episodeNumber")]
    public int EpisodeNumber { get; init; }

    [BsonElement("watchedAt")]
    [BsonIgnoreIfNull]
    public DateTimeOffset? WatchedAt { get; init; }

    public static MongoScrobCompletedHistoryEventDocument FromDomain(
        ScrobCompletedHistoryEvent historyEvent)
    {
        ArgumentNullException.ThrowIfNull(historyEvent);
        return new MongoScrobCompletedHistoryEventDocument
        {
            SourceEventId = historyEvent.SourceEventId,
            TmdbId = historyEvent.TmdbId,
            SeasonNumber = historyEvent.SeasonNumber,
            EpisodeNumber = historyEvent.EpisodeNumber,
            WatchedAt = historyEvent.WatchedAt
        };
    }

    public ScrobCompletedHistoryEvent ToDomain() => new(
        SourceEventId,
        TmdbId,
        SeasonNumber,
        EpisodeNumber,
        WatchedAt);
}
