using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Infrastructure;

public sealed class MongoMovieRatingsDocument
{
    [BsonId]
    public int TmdbId { get; init; }

    public double? Imdb { get; init; }

    public int? RottenTomatoes { get; init; }

    public int? Metacritic { get; init; }

    public double? Letterboxd { get; init; }

    public string Source { get; init; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed class MongoMovieRatingsRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IMovieRatingsRepository
{
    private readonly IMongoCollection<MongoMovieRatingsDocument> collection =
        database.GetCollection<MongoMovieRatingsDocument>(options.Value.MovieRatingsCollectionName);

    public async Task<IReadOnlyDictionary<int, StoredMovieRatings>> GetAllAsync(
        CancellationToken cancellationToken)
    {
        List<MongoMovieRatingsDocument> documents = await collection
            .Find(FilterDefinition<MongoMovieRatingsDocument>.Empty)
            .ToListAsync(cancellationToken);

        return documents.ToDictionary(
            document => document.TmdbId,
            document => new StoredMovieRatings(
                document.TmdbId,
                new MovieRatings(
                    document.Imdb,
                    document.RottenTomatoes,
                    document.Metacritic,
                    document.Letterboxd),
                document.Source,
                document.UpdatedAt));
    }

    public async Task SaveAsync(
        IReadOnlyList<StoredMovieRatings> ratings,
        CancellationToken cancellationToken)
    {
        if (ratings.Count == 0)
        {
            return;
        }

        await collection.BulkWriteAsync(
            ratings.Select(entry => new ReplaceOneModel<MongoMovieRatingsDocument>(
                Builders<MongoMovieRatingsDocument>.Filter.Eq(document => document.TmdbId, entry.TmdbId),
                new MongoMovieRatingsDocument
                {
                    TmdbId = entry.TmdbId,
                    Imdb = entry.Ratings.Imdb,
                    RottenTomatoes = entry.Ratings.RottenTomatoes,
                    Metacritic = entry.Ratings.Metacritic,
                    Letterboxd = entry.Ratings.Letterboxd,
                    Source = entry.Source,
                    UpdatedAt = entry.UpdatedAt
                })
            {
                IsUpsert = true
            }),
            cancellationToken: cancellationToken);
    }
}
