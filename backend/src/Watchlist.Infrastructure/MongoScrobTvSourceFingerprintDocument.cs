using MongoDB.Bson.Serialization.Attributes;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed record MongoScrobTvSourceFingerprintDocument
{
    [BsonElement("listId")]
    public int ListId { get; init; }

    [BsonElement("listUpdatedAt")]
    public DateTimeOffset ListUpdatedAt { get; init; }

    [BsonElement("listItemCount")]
    public int ListItemCount { get; init; }

    [BsonElement("listMembershipHash")]
    public string ListMembershipHash { get; init; } = string.Empty;

    [BsonElement("historyTotalCount")]
    public int HistoryTotalCount { get; init; }

    [BsonElement("newestCompletedEvent")]
    [BsonIgnoreIfNull]
    public MongoScrobCompletedHistoryEventDocument? NewestCompletedEvent { get; init; }

    [BsonElement("nextUpIdentityHash")]
    public string NextUpIdentityHash { get; init; } = string.Empty;

    public static MongoScrobTvSourceFingerprintDocument FromDomain(
        ScrobTvSourceFingerprint fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        return new MongoScrobTvSourceFingerprintDocument
        {
            ListId = fingerprint.ListId,
            ListUpdatedAt = fingerprint.ListUpdatedAt,
            ListItemCount = fingerprint.ListItemCount,
            ListMembershipHash = fingerprint.ListMembershipHash,
            HistoryTotalCount = fingerprint.HistoryTotalCount,
            NewestCompletedEvent = fingerprint.NewestCompletedEvent is null
                ? null
                : MongoScrobCompletedHistoryEventDocument.FromDomain(
                    fingerprint.NewestCompletedEvent),
            NextUpIdentityHash = fingerprint.NextUpIdentityHash
        };
    }

    public ScrobTvSourceFingerprint ToDomain() => new(
        ListId,
        ListUpdatedAt,
        ListItemCount,
        ListMembershipHash,
        HistoryTotalCount,
        NewestCompletedEvent?.ToDomain(),
        NextUpIdentityHash);
}
