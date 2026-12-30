using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoMovieMirrorDocument
{
    public const string SingletonId = "movie_mirror";

    [BsonId]
    public string Id { get; init; } = SingletonId;

    public bool HasExport { get; init; }

    public IReadOnlyList<int> Watched { get; init; } = [];

    public IReadOnlyList<MongoCopiedRatingDocument> Ratings { get; init; } = [];

    public IReadOnlyList<int> Listed { get; init; } = [];

    public IReadOnlyList<MongoMissingMovieDocument> Missing { get; init; } = [];

    public IReadOnlyList<string> Reported { get; init; } = [];
}

public sealed class MongoCopiedRatingDocument
{
    public int TmdbId { get; init; }

    public int Rating { get; init; }
}

public sealed class MongoMissingMovieDocument
{
    public string Key { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public DateTime SinceUtc { get; init; }
}

public sealed class MongoMovieMirrorRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IMovieMirrorRepository
{
    private readonly IMongoCollection<MongoMovieMirrorDocument> collection =
        database.GetCollection<MongoMovieMirrorDocument>(options.Value.SettingsCollectionName);

    public async Task<MovieMirrorState> GetAsync(CancellationToken cancellationToken)
    {
        MongoMovieMirrorDocument? document = await collection
            .Find(stored => stored.Id == MongoMovieMirrorDocument.SingletonId)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null
            ? MovieMirrorState.Empty
            : new MovieMirrorState(
                document.HasExport,
                document.Watched.ToHashSet(),
                document.Ratings.ToDictionary(rating => rating.TmdbId, rating => rating.Rating),
                document.Listed.ToHashSet(),
                document.Missing
                    .Select(movie => new MissingMovie(
                        movie.Key,
                        movie.Title,
                        new DateTimeOffset(DateTime.SpecifyKind(movie.SinceUtc, DateTimeKind.Utc))))
                    .ToArray(),
                document.Reported.ToHashSet());
    }

    public async Task SaveAsync(MovieMirrorState state, CancellationToken cancellationToken)
    {
        await collection.ReplaceOneAsync(
            stored => stored.Id == MongoMovieMirrorDocument.SingletonId,
            new MongoMovieMirrorDocument
            {
                HasExport = state.HasExport,
                Watched = state.Watched.ToArray(),
                Ratings = state.Ratings
                    .Select(rating => new MongoCopiedRatingDocument { TmdbId = rating.Key, Rating = rating.Value })
                    .ToArray(),
                Listed = state.Listed.ToArray(),
                Missing = state.Missing
                    .Select(movie => new MongoMissingMovieDocument
                    {
                        Key = movie.Key,
                        Title = movie.Title,
                        SinceUtc = movie.Since.UtcDateTime
                    })
                    .ToArray(),
                Reported = state.Reported.ToArray()
            },
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }
}
