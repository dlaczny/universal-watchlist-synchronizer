using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace Watchlist.Infrastructure;

public sealed class MongoTvIndexHostedService(
    IMongoDatabase database,
    IOptions<MongoDbOptions> options) : IHostedService
{
    public const string LegacyGenerationIdentityIndexName =
        "ux_tv_shows_generation_identity";

    public static IReadOnlyList<CreateIndexModel<MongoTvShowDocument>>
        CreateShowIndexModels()
    {
        IndexKeysDefinitionBuilder<MongoTvShowDocument> keys =
            Builders<MongoTvShowDocument>.IndexKeys;
        FilterDefinitionBuilder<MongoTvShowDocument> filters =
            Builders<MongoTvShowDocument>.Filter;
        return
        [
            new CreateIndexModel<MongoTvShowDocument>(
                keys
                    .Ascending(document => document.DocumentKind)
                    .Ascending(document => document.GenerationId)
                    .Ascending(document => document.TraktId),
                new CreateIndexOptions<MongoTvShowDocument>
                {
                    Name = "ux_tv_shows_generation_trakt_identity_v2",
                    Unique = true,
                    PartialFilterExpression = filters.And(
                        filters.Eq(
                            document => document.DocumentKind,
                            MongoTvShowDocument.GenerationDocumentKind),
                        filters.Gt(document => document.TraktId, 0))
                }),
            new CreateIndexModel<MongoTvShowDocument>(
                keys
                    .Ascending(document => document.DocumentKind)
                    .Ascending(document => document.GenerationId)
                    .Ascending(document => document.TmdbId),
                new CreateIndexOptions<MongoTvShowDocument>
                {
                    Name = "ux_tv_shows_generation_tmdb_identity_v3",
                    Unique = true,
                    PartialFilterExpression = filters.And(
                        filters.Eq(
                            document => document.DocumentKind,
                            MongoTvShowDocument.GenerationDocumentKind),
                        filters.Eq(document => document.SchemaVersion, "3"),
                        filters.Gt(document => document.TmdbId, 0))
                }),
            new CreateIndexModel<MongoTvShowDocument>(
                keys
                    .Ascending(document => document.DocumentKind)
                    .Ascending(document => document.TvdbId),
                new CreateIndexOptions
                {
                    Name = "ix_tv_shows_document_kind_tvdb_id"
                }),
            new CreateIndexModel<MongoTvShowDocument>(
                keys
                    .Ascending(document => document.DocumentKind)
                    .Ascending(document => document.TmdbId),
                new CreateIndexOptions
                {
                    Name = "ix_tv_shows_document_kind_tmdb_id"
                })
        ];
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        MongoDbOptions configured = options.Value;
        IMongoCollection<MongoTvShowDocument> shows =
            database.GetCollection<MongoTvShowDocument>(configured.TvShowsCollectionName);
        IMongoCollection<MongoTvSyncManifestDocument> manifests =
            database.GetCollection<MongoTvSyncManifestDocument>(
                configured.TvSyncManifestsCollectionName);
        IMongoCollection<MongoTvLifecycleEventDocument> lifecycleEvents =
            database.GetCollection<MongoTvLifecycleEventDocument>(
                configured.TvLifecycleEventsCollectionName);

        await shows.Indexes.CreateManyAsync(
            CreateShowIndexModels(),
            cancellationToken);
        await DropLegacyGenerationIdentityIndexAsync(shows, cancellationToken)
            .ConfigureAwait(false);

        IndexKeysDefinitionBuilder<MongoTvSyncManifestDocument> manifestKeys =
            Builders<MongoTvSyncManifestDocument>.IndexKeys;
        FilterDefinitionBuilder<MongoTvSyncManifestDocument> manifestFilters =
            Builders<MongoTvSyncManifestDocument>.Filter;
        await manifests.Indexes.CreateOneAsync(
            new CreateIndexModel<MongoTvSyncManifestDocument>(
                manifestKeys.Ascending(document => document.GenerationId),
                new CreateIndexOptions<MongoTvSyncManifestDocument>
                {
                    Name = "ux_tv_sync_manifests_generation_id",
                    Unique = true,
                    PartialFilterExpression = manifestFilters.Eq(
                        document => document.DocumentKind,
                        MongoTvSyncManifestDocument.ManifestDocumentKind)
                }),
            cancellationToken: cancellationToken);

        IndexKeysDefinitionBuilder<MongoTvLifecycleEventDocument> eventKeys =
            Builders<MongoTvLifecycleEventDocument>.IndexKeys;
        await lifecycleEvents.Indexes.CreateOneAsync(
            new CreateIndexModel<MongoTvLifecycleEventDocument>(
                eventKeys
                    .Ascending(document => document.GenerationId)
                    .Ascending(document => document.TraktId)
                    .Ascending(document => document.LifecycleVersion),
                new CreateIndexOptions
                {
                    Name = "ix_tv_lifecycle_events_generation_trakt_version"
                }),
            cancellationToken: cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private static async Task DropLegacyGenerationIdentityIndexAsync(
        IMongoCollection<MongoTvShowDocument> shows,
        CancellationToken cancellationToken)
    {
        try
        {
            await shows.Indexes.DropOneAsync(
                LegacyGenerationIdentityIndexName,
                cancellationToken).ConfigureAwait(false);
        }
        catch (MongoCommandException exception) when (
            exception.Code == 27
            || string.Equals(exception.CodeName, "IndexNotFound", StringComparison.Ordinal))
        {
            // The exact legacy index was already absent or removed by another instance.
        }
    }
}
