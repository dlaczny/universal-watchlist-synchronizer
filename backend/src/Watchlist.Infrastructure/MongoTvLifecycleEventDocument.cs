using MongoDB.Bson.Serialization.Attributes;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

public sealed record MongoTvLifecycleEventDocument
{
    // Mongo identity is attempt-scoped; EventId remains the stable lifecycle identity.
    [BsonId]
    public string Id { get; init; } = string.Empty;

    [BsonElement("eventId")]
    public string EventId { get; init; } = string.Empty;

    [BsonElement("schemaVersion")]
    [BsonIgnoreIfNull]
    public string? SchemaVersion { get; init; }

    [BsonElement("traktId")]
    [BsonIgnoreIfNull]
    public long? TraktId { get; init; }

    [BsonElement("tmdbId")]
    [BsonIgnoreIfNull]
    public int? TmdbId { get; init; }

    [BsonElement("lifecycleVersion")]
    public long LifecycleVersion { get; init; }

    [BsonElement("generationId")]
    public string GenerationId { get; init; } = string.Empty;

    [BsonElement("eventType")]
    public string EventType { get; init; } = string.Empty;

    [BsonElement("occurredAt")]
    public DateTimeOffset OccurredAt { get; init; }

    [BsonElement("predicateHash")]
    public string PredicateHash { get; init; } = string.Empty;

    [BsonElement("reason")]
    public string Reason { get; init; } = string.Empty;

    public static MongoTvLifecycleEventDocument FromDomain(TvLifecycleEvent lifecycleEvent)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        bool isV3 = string.Equals(lifecycleEvent.SchemaVersion, "3", StringComparison.Ordinal);
        if (isV3 && (lifecycleEvent.TmdbId is not > 0 || lifecycleEvent.TraktId is not null))
        {
            throw new ArgumentException("Schema-v3 lifecycle event is invalid.", nameof(lifecycleEvent));
        }

        return new MongoTvLifecycleEventDocument
        {
            Id = CreatePhysicalId(lifecycleEvent.GenerationId, lifecycleEvent.Id),
            EventId = lifecycleEvent.Id,
            SchemaVersion = isV3 ? "3" : null,
            TraktId = isV3 ? null : lifecycleEvent.TraktId,
            TmdbId = isV3 ? lifecycleEvent.TmdbId : null,
            LifecycleVersion = lifecycleEvent.Version,
            GenerationId = lifecycleEvent.GenerationId,
            EventType = lifecycleEvent.EventType,
            OccurredAt = lifecycleEvent.OccurredAt,
            PredicateHash = lifecycleEvent.PredicateHash,
            Reason = lifecycleEvent.Reason
        };
    }

    public TvLifecycleEvent ToDomain()
    {
        if (!string.Equals(
                Id,
                CreatePhysicalId(GenerationId, EventId),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("tv_lifecycle_event_identity_invalid");
        }

        if (string.Equals(SchemaVersion, "3", StringComparison.Ordinal))
        {
            if (TmdbId is not > 0 || TraktId is not null)
            {
                throw new InvalidOperationException("tv_lifecycle_event_identity_invalid");
            }

            return TvLifecycleEvent.CreateV3(
                EventId,
                TmdbId.Value,
                LifecycleVersion,
                GenerationId,
                EventType,
                OccurredAt,
                PredicateHash,
                Reason);
        }

        if (TraktId is not > 0 || TmdbId is not null)
        {
            throw new InvalidOperationException("tv_lifecycle_event_identity_invalid");
        }

        return new TvLifecycleEvent(
            EventId,
            TraktId.Value,
            LifecycleVersion,
            GenerationId,
            EventType,
            OccurredAt,
            PredicateHash,
            Reason);
    }

    private static string CreatePhysicalId(string generationId, string eventId)
    {
        return $"generation:{generationId}:{eventId}";
    }
}
