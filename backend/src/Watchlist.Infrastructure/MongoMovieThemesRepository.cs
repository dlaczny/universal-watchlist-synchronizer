using System.Globalization;
using Microsoft.Extensions.Options;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class MongoMovieThemesDocument
{
    [BsonId]
    public int TmdbId { get; init; }

    public IReadOnlyList<string> Keywords { get; init; } = [];

    public int? SagaId { get; init; }

    public string? SagaName { get; init; }

    public string? ReleaseDate { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed class MongoMovieThemesRepository(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IMovieThemesRepository
{
    private const string DateFormat = "yyyy-MM-dd";

    private readonly IMongoCollection<MongoMovieThemesDocument> collection =
        database.GetCollection<MongoMovieThemesDocument>(options.Value.MovieThemesCollectionName);

    public async Task<IReadOnlyDictionary<int, MovieThemes>> GetAllAsync(CancellationToken cancellationToken)
    {
        List<MongoMovieThemesDocument> documents = await collection
            .Find(FilterDefinition<MongoMovieThemesDocument>.Empty)
            .ToListAsync(cancellationToken);

        return documents.ToDictionary(
            document => document.TmdbId,
            document => new MovieThemes(
                document.TmdbId,
                document.Keywords,
                document.SagaId,
                document.SagaName,
                document.ReleaseDate is null
                    ? null
                    : DateOnly.ParseExact(document.ReleaseDate, DateFormat, CultureInfo.InvariantCulture),
                document.UpdatedAt));
    }

    public async Task SaveAsync(MovieThemes themes, CancellationToken cancellationToken)
    {
        await collection.ReplaceOneAsync(
            document => document.TmdbId == themes.TmdbId,
            new MongoMovieThemesDocument
            {
                TmdbId = themes.TmdbId,
                Keywords = themes.Keywords,
                SagaId = themes.SagaId,
                SagaName = themes.SagaName,
                ReleaseDate = themes.ReleaseDate?.ToString(DateFormat, CultureInfo.InvariantCulture),
                UpdatedAt = themes.UpdatedAt
            },
            new ReplaceOptions { IsUpsert = true },
            cancellationToken);
    }
}
