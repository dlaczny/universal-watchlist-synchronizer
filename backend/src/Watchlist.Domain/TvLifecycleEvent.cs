namespace Watchlist.Domain;

public sealed record TvLifecycleEvent(
    string Id,
    long? TraktId,
    long Version,
    string GenerationId,
    string EventType,
    DateTimeOffset OccurredAt,
    string PredicateHash,
    string Reason)
{
    public int? TmdbId { get; init; }

    public string SchemaVersion { get; init; } = "2";

    public static TvLifecycleEvent CreateV3(
        string id,
        int tmdbId,
        long version,
        string generationId,
        string eventType,
        DateTimeOffset occurredAt,
        string predicateHash,
        string reason)
    {
        if (tmdbId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tmdbId));
        }

        return new TvLifecycleEvent(
            id,
            null,
            version,
            generationId,
            eventType,
            occurredAt,
            predicateHash,
            reason)
        {
            TmdbId = tmdbId,
            SchemaVersion = "3"
        };
    }
}
