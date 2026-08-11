using MongoDB.Bson.Serialization.Attributes;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

public sealed class MongoTvSourceMembershipDocument
{
    [BsonElement("scrobWatchlist")]
    public bool ScrobWatchlist { get; init; }

    [BsonElement("scrobNextUp")]
    public bool ScrobNextUp { get; init; }

    public static MongoTvSourceMembershipDocument FromDomain(TvSourceMembership membership)
    {
        ArgumentNullException.ThrowIfNull(membership);
        return new MongoTvSourceMembershipDocument
        {
            ScrobWatchlist = membership.ScrobWatchlist,
            ScrobNextUp = membership.ScrobNextUp
        };
    }

    public TvSourceMembership ToDomain() => new(ScrobWatchlist, ScrobNextUp);
}
