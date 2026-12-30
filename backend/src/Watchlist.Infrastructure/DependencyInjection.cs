using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddWatchlistInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<MongoDbOptions>(configuration.GetSection(MongoDbOptions.SectionName));
        services.AddOptions<LetterboxdOptions>()
            .Bind(configuration.GetSection(LetterboxdOptions.SectionName))
            .Validate(IsValidWatchlistUrl, "Letterboxd:WatchlistUrl must be an absolute HTTP or HTTPS URL.")
            .ValidateOnStart();
        IConfigurationSection tmdbSection = configuration.GetSection(TmdbOptions.SectionName);
        services.AddOptions<TmdbOptions>()
            .Bind(tmdbSection)
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _), "Tmdb:BaseUrl must be absolute.")
            .Validate(options => Uri.TryCreate(options.ImageBaseUrl, UriKind.Absolute, out _), "Tmdb:ImageBaseUrl must be absolute.")
            .Validate(
                options => options.ProviderRegion.Length == 2
                    && options.ProviderRegion.All(character => character is >= 'A' and <= 'Z'),
                "Tmdb:ProviderRegion must be an uppercase ISO alpha-2 code.")
            .Validate(
                options => options.OwnedProviderIds.Count > 0
                    && options.OwnedProviderIds.All(providerId => providerId > 0)
                    && options.OwnedProviderIds.Distinct().Count() == options.OwnedProviderIds.Count,
                "Tmdb:OwnedProviderIds must contain unique positive IDs.")
            .Validate(
                options => options.ProviderCacheLifetime > TimeSpan.Zero,
                "Tmdb:ProviderCacheLifetime must be positive.")
            .Validate(
                options => options.MetadataRefreshInterval > TimeSpan.Zero,
                "Tmdb:MetadataRefreshInterval must be positive.")
            .ValidateOnStart();
        services.AddOptions<JustWatchOptions>()
            .Bind(configuration.GetSection(JustWatchOptions.SectionName))
            .Validate(
                options => Uri.TryCreate(options.GraphQlUrl, UriKind.Absolute, out Uri? uri)
                    && uri.Scheme == Uri.UriSchemeHttps,
                "JustWatch:GraphQlUrl must be an absolute HTTPS URL.")
            .Validate(
                options => options.HttpTimeout > TimeSpan.Zero
                    && options.HttpTimeout <= TimeSpan.FromMinutes(1),
                "JustWatch:HttpTimeout must be between zero and one minute.")
            .Validate(
                options => options.CacheLifetime > TimeSpan.Zero
                    && options.PopularLifetime > TimeSpan.Zero
                    && options.FailureBackoff > TimeSpan.Zero,
                "JustWatch cache and backoff durations must be positive.")
            .ValidateOnStart();
        services.AddOptions<ScrobOptions>()
            .Bind(configuration.GetSection(ScrobOptions.SectionName))
            .Validate(
                IsValidScrobBaseUrl,
                "Scrob:BaseUrl must use HTTPS or explicitly allowed private-LAN HTTP.")
            .Validate(
                options => !options.Enabled || options.ListId > 0,
                "Scrob:ListId must be positive.")
            .Validate(
                options => !options.Enabled || !string.IsNullOrWhiteSpace(options.ApiKey),
                "Scrob:ApiKey must not be empty.")
            .Validate(
                options => options.SourcePollInterval == TimeSpan.FromMinutes(5),
                "Scrob:SourcePollInterval must be five minutes.")
            .Validate(
                options => options.FullSyncInterval == TimeSpan.FromHours(6),
                "Scrob:FullSyncInterval must be six hours.")
            .Validate(
                options => options.MaximumStartupJitter >= TimeSpan.Zero
                    && options.MaximumStartupJitter <= options.SourcePollInterval,
                "Scrob:MaximumStartupJitter must be between zero and the source poll interval.")
            .Validate(
                options => options.HttpTimeout > TimeSpan.Zero
                    && options.HttpTimeout <= TimeSpan.FromMinutes(5)
                    && options.HttpTimeout != Timeout.InfiniteTimeSpan,
                "Scrob:HttpTimeout must be finite and no greater than five minutes.")
            .Validate(
                options => options.HistoryPageSize == 100,
                "Scrob:HistoryPageSize must be 100.")
            .Validate(
                options => options.MaximumHistoryPages is >= 1 and <= 10_000,
                "Scrob:MaximumHistoryPages must be between 1 and 10000.")
            .Validate(
                options => options.MaximumHistoryItems >= options.HistoryPageSize
                    && options.MaximumHistoryItems
                        <= (long)options.MaximumHistoryPages * options.HistoryPageSize,
                "Scrob:MaximumHistoryItems must fit within the configured page bound.")
            .Validate(
                options => options.MaximumNextUpItems is >= 1 and <= 100_000,
                "Scrob:MaximumNextUpItems must be between 1 and 100000.")
            .Validate(
                options => options.MaximumResponseBytes is >= 1_024 and <= 64 * 1024 * 1024,
                "Scrob:MaximumResponseBytes must be between 1 KiB and 64 MiB.")
            .ValidateOnStart();
        services.AddOptions<TvGenerationRetentionOptions>()
            .Bind(configuration.GetSection(TvGenerationRetentionOptions.SectionName))
            .Validate(
                options => options.MaxAge > TimeSpan.Zero,
                "TvGenerationRetention:MaxAge must be positive.")
            .Validate(
                options => options.MaxGenerations >= 1,
                "TvGenerationRetention:MaxGenerations must be at least one.")
            .Validate(
                options => options.OrphanGracePeriod >= TimeSpan.FromHours(1),
                "TvGenerationRetention:OrphanGracePeriod must be at least one hour.")
            .ValidateOnStart();
        services.AddSingleton(serviceProvider =>
        {
            TvGenerationRetentionOptions options = serviceProvider
                .GetRequiredService<IOptions<TvGenerationRetentionOptions>>()
                .Value;
            return new TvGenerationRetentionPolicy(
                options.MaxAge,
                options.MaxGenerations,
                options.OrphanGracePeriod);
        });
        services.AddSingleton<TvGenerationRetentionPlanner>();
        services.PostConfigure<TmdbOptions>(options =>
        {
            IConfigurationSection providerIdsSection = tmdbSection.GetSection(nameof(TmdbOptions.OwnedProviderIds));
            if (providerIdsSection.GetChildren().Any())
            {
                int[] configuredProviderIds = providerIdsSection.Get<int[]>() ?? [];
                options.OwnedProviderIds = configuredProviderIds;
            }
        });
        services.AddSingleton(serviceProvider =>
        {
            TmdbOptions tmdbOptions = serviceProvider.GetRequiredService<IOptions<TmdbOptions>>().Value;
            return new TmdbEnrichmentSettings(
                tmdbOptions.ProviderRegion,
                tmdbOptions.OwnedProviderIds,
                tmdbOptions.MetadataRefreshInterval,
                tmdbOptions.ProviderCacheLifetime)
            {
                LinkProviderIds = tmdbOptions.OwnedProviderIds
                    .Union(StreamingServices.All.Select(service => service.ProviderId))
                    .ToArray()
            };
        });
        services.AddSingleton<IMongoClient>(serviceProvider =>
        {
            MongoDbOptions options = serviceProvider.GetRequiredService<IOptions<MongoDbOptions>>().Value;
            return new MongoClient(options.ConnectionString);
        });
        services.AddSingleton(serviceProvider =>
        {
            MongoDbOptions options = serviceProvider.GetRequiredService<IOptions<MongoDbOptions>>().Value;
            IMongoClient client = serviceProvider.GetRequiredService<IMongoClient>();
            return client.GetDatabase(options.DatabaseName);
        });
        services.AddSingleton<ITmdbProviderCatalogRepository, MongoTmdbProviderCatalogRepository>();
        services.AddHttpClient(ScrobTvClient.HttpClientName, (serviceProvider, httpClient) =>
            {
                ScrobOptions options = serviceProvider
                    .GetRequiredService<IOptions<ScrobOptions>>()
                    .Value;
                httpClient.BaseAddress = new Uri(options.BaseUrl);
                httpClient.Timeout = options.HttpTimeout;
                httpClient.MaxResponseContentBufferSize = options.MaximumResponseBytes;
            })
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false
            });
        services.AddSingleton<IScrobTvClient, ScrobTvClient>();
        services.AddSingleton<ScrobTvSourceCollector>();
        services.AddSingleton<IScrobTvSourceCollector>(serviceProvider =>
            serviceProvider.GetRequiredService<ScrobTvSourceCollector>());
        services.AddSingleton<ITvSourceFingerprintReader>(serviceProvider =>
            serviceProvider.GetRequiredService<IScrobTvClient>());
        services.AddTraktTvSource(configuration);
        services.AddSingleton<IWatchlistReadRepository, MongoWatchlistReadRepository>();
        services.AddSingleton<IWatchlistExportRepository, MongoWatchlistExportRepository>();
        services.AddSingleton<IWatchlistWriteRepository, MongoWatchlistWriteRepository>();
        services.AddSingleton<ITvGenerationRepository, MongoTvGenerationRepository>();
        services.AddSingleton<
            ITvGenerationRetentionRepository,
            MongoTvGenerationRetentionRepository>();
        services.AddSingleton<ITvGenerationRetentionService, TvGenerationRetentionService>();
        services.AddSingleton<ITvShowReadRepository, MongoTvShowReadRepository>();
        services.AddSingleton<ILegacyTvMigrationService, MongoLegacyTvMigrationService>();
        services.AddSingleton<ITvSyncOperationCoordinator, TvSyncOperationCoordinator>();
        services.AddSingleton<ILetterboxdSourceSnapshotRepository, MongoLetterboxdSourceSnapshotRepository>();
        services.AddSingleton<ITmdbMovieMetadataRepository, MongoTmdbMovieMetadataRepository>();
        services.AddSingleton<ISyncStatusReadRepository, MongoSyncStatusReadRepository>();
        services.AddOptions<PlexOptions>()
            .Bind(configuration.GetSection(PlexOptions.SectionName))
            .Validate(options => string.IsNullOrWhiteSpace(options.BaseUrl)
                || Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _), "Plex:BaseUrl must be absolute.")
            .ValidateOnStart();

        services.AddHttpClient<IPlexLibraryClient, PlexLibraryClient>(ConfigurePlexClient);
        services.AddHttpClient<ISeriesLibraryClient, PlexLibraryClient>(ConfigurePlexClient);
        services.AddSingleton<ISeriesLibraryCache>(provider => new SeriesLibraryCache(
            provider.GetRequiredService<ISeriesLibraryClient>,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<SeriesLibraryCache>>()));

        static void ConfigurePlexClient(IServiceProvider serviceProvider, HttpClient httpClient)
        {
            PlexOptions options = serviceProvider.GetRequiredService<IOptions<PlexOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                httpClient.BaseAddress = new Uri(options.BaseUrl);
            }
        }
        services.AddSingleton<IPlexMovieInventoryRepository, MongoPlexMovieInventoryRepository>();
        services.AddScoped<IPlexMovieSyncService, PlexMovieSyncService>();
        services.AddScoped<IMovieSyncService, MovieSyncService>();
        services.AddScoped<IAvailabilityRefreshService, AvailabilityRefreshService>();
        services.AddScoped<ICombinedSyncService, CombinedSyncService>();
        services.AddScoped<ITvExportService, TvExportService>();
        services.AddScoped<ITvStatusService, TvStatusService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITvSyncDelay, TimeProviderTvSyncDelay>();
        services.AddSingleton<ITvSyncStartupJitter, RandomTvSyncStartupJitter>();
        services.AddSingleton<LetterboxdSyncGate>();
        services.AddSingleton<IHttpRetryDelay, DefaultHttpRetryDelay>();
        services.AddHttpClient<ILetterboxdWatchlistClient, LetterboxdWatchlistClient>();
        services.AddHttpClient<ITmdbMovieClient, TmdbMovieClient>((serviceProvider, httpClient) =>
        {
            TmdbOptions options = serviceProvider.GetRequiredService<IOptions<TmdbOptions>>().Value;
            httpClient.BaseAddress = new Uri(options.BaseUrl);
        });
        services.AddHttpClient(JustWatchStreamingLinkClient.HttpClientName, (serviceProvider, httpClient) =>
        {
            httpClient.Timeout = serviceProvider
                .GetRequiredService<IOptions<JustWatchOptions>>()
                .Value
                .HttpTimeout;
            httpClient.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        });
        services.AddSingleton<IStreamingLinkClient, JustWatchStreamingLinkClient>();
        services.AddSingleton<RecentlyWatchedEpisodes>();
        services.AddSingleton<ISeriesLinkClient, JustWatchSeriesLinkClient>();
        services.AddSingleton<IVodCatalog, JustWatchVodCatalog>();
        services.AddSingleton<IVodPlayRepository, MongoVodPlayRepository>();
        services.AddTransient<VodPlayRecognizer>();
        services.AddHttpClient<IMovieSearchClient, TmdbMovieSearchClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(10));
        services.AddOptions<RadarrOptions>()
            .Bind(configuration.GetSection(RadarrOptions.SectionName))
            .Validate(options => string.IsNullOrWhiteSpace(options.BaseUrl)
                || Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _), "Radarr:BaseUrl must be absolute.")
            .ValidateOnStart();
        // Radarr reads metadata from the internet before it answers.
        services.AddHttpClient<IMovieDownloadClient, RadarrDownloadClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(60));
        services.AddOptions<SonarrOptions>()
            .Bind(configuration.GetSection(SonarrOptions.SectionName))
            .Validate(options => string.IsNullOrWhiteSpace(options.BaseUrl)
                || Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _), "Sonarr:BaseUrl must be absolute.")
            .ValidateOnStart();
        services.AddTransient<SeriesRequestService>();
        services.AddSingleton<ISeasonAutomationRepository, MongoSeasonAutomationRepository>();
        services.AddTransient<SeasonAutomationService>();
        if (configuration.GetValue<bool>($"{SonarrOptions.SectionName}:{nameof(SonarrOptions.AutomaticSeasons)}"))
        {
            services.AddHostedService<SeasonAutomationHostedService>();
        }

        services.AddHttpClient<ISeriesDownloadClient, SonarrDownloadClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(60));
        services.AddOptions<NotificationOptions>()
            .Bind(configuration.GetSection(NotificationOptions.SectionName))
            .Validate(options => string.IsNullOrWhiteSpace(options.WebhookUrl)
                || Uri.TryCreate(options.WebhookUrl, UriKind.Absolute, out _), "Notifications:WebhookUrl must be absolute.")
            .ValidateOnStart();
        if (!string.IsNullOrWhiteSpace(
            configuration[$"{NotificationOptions.SectionName}:{nameof(NotificationOptions.WebhookUrl)}"]))
        {
            services.AddHttpClient<ICompletedDownloadsClient, CompletedDownloadsClient>(httpClient =>
                httpClient.Timeout = TimeSpan.FromSeconds(60));
            // The address is a secret, so requests to it are not logged.
            services.AddHttpClient<IPhoneNotifier, WebhookPhoneNotifier>(httpClient =>
                    httpClient.Timeout = TimeSpan.FromSeconds(15))
                .RemoveAllLoggers();
            services.AddSingleton<IReadyToWatchRepository, MongoReadyToWatchRepository>();
            services.AddTransient<ReadyToWatchService>();
            services.AddHostedService<ReadyToWatchHostedService>();
            services.AddSingleton<IRatingReminderRepository, MongoReadyToWatchRepository>();
            services.AddTransient<RatingReminderService>();
            services.AddHostedService<RatingReminderHostedService>();
        }

        services.AddSingleton<IWatchedCleanupRepository, MongoWatchedCleanupRepository>();
        services.AddSingleton<IRemovalRequestRepository, MongoWatchedCleanupRepository>();
        // A search asks every indexer before it answers.
        services.AddHttpClient<IStoredTitlesClient, StoredTitlesClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromMinutes(3));
        services.AddHttpClient<IPlaybackClient, PlexPlaybackClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(60));
        services.AddHttpClient<IMovieDiaryClient, LetterboxdDiaryClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<IDiaryEntryClient, LetterboxdDiaryClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(30));
        services.AddTransient<WatchedCleanupService>();
        services.Configure<CleanupOptions>(configuration.GetSection(CleanupOptions.SectionName));
        services.AddHostedService<WatchedCleanupHostedService>();

        services.AddOptions<MdbListOptions>()
            .Bind(configuration.GetSection(MdbListOptions.SectionName))
            .Validate(
                options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out Uri? uri)
                    && uri.Scheme == Uri.UriSchemeHttps,
                "MdbList:BaseUrl must be an absolute HTTPS URL.")
            .ValidateOnStart();
        services.AddHttpClient(MdbListRatingsSource.HttpClientName, httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<JustWatchCatalogClient>();
        services.AddSingleton<IStreamingCatalogClient>(serviceProvider =>
            serviceProvider.GetRequiredService<JustWatchCatalogClient>());
        services.AddSingleton<IPopularTitlesClient>(serviceProvider =>
            serviceProvider.GetRequiredService<JustWatchCatalogClient>());
        // Order matters: MDBList knows every rating, JustWatch only two of them.
        services.AddSingleton<IMovieRatingsSource, MdbListRatingsSource>();
        services.AddSingleton<IMovieRatingsSource>(serviceProvider =>
            serviceProvider.GetRequiredService<JustWatchCatalogClient>());
        services.AddSingleton<IMovieRatingsRepository, MongoMovieRatingsRepository>();
        services.AddSingleton<IStreamingServiceSelectionRepository, MongoStreamingServiceSelectionRepository>();
        services.AddScoped<IMovieRatingsRefreshService, MovieRatingsRefreshService>();
        services.AddHttpClient<IMovieThemesClient, TmdbMovieThemesClient>(httpClient =>
            httpClient.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IMovieThemesRepository, MongoMovieThemesRepository>();
        services.AddScoped<IMovieThemesRefreshService, MovieThemesRefreshService>();
        services.AddScoped<StreamingServiceSelectionService>();
        services.AddScoped<ILetterboxdMovieSyncService, LetterboxdMovieSyncService>();
        services.AddScoped<ITmdbMovieEnrichmentService, TmdbMovieEnrichmentService>();
        services.AddHttpClient(TmdbTvMetadataClient.HttpClientName, (serviceProvider, httpClient) =>
        {
            TmdbOptions options = serviceProvider.GetRequiredService<IOptions<TmdbOptions>>().Value;
            httpClient.BaseAddress = new Uri(options.BaseUrl);
        });
        services.AddSingleton<ITmdbTvMetadataClient, TmdbTvMetadataClient>();
        services.AddSingleton<ITmdbTvEnrichmentService, TmdbTvEnrichmentService>();
        bool traktEnabled = configuration.GetValue<bool>(
            $"{TraktOptions.SectionName}:{nameof(TraktOptions.Enabled)}");
        services.AddSingleton<ITvSyncService>(serviceProvider =>
        {
            ScrobOptions scrobOptions = serviceProvider
                .GetRequiredService<IOptions<ScrobOptions>>()
                .Value;
            return TvSyncService.CreateScrob(
                serviceProvider.GetRequiredService<IScrobTvSourceCollector>(),
                traktEnabled ? TraktTvSource.WatchlistId : scrobOptions.ListId,
                serviceProvider.GetRequiredService<ITmdbTvEnrichmentService>(),
                serviceProvider.GetRequiredService<ITvGenerationRepository>(),
                serviceProvider.GetRequiredService<ITvGenerationRetentionService>(),
                serviceProvider.GetRequiredService<ITvSyncOperationCoordinator>(),
                serviceProvider.GetRequiredService<TimeProvider>());
        });
        services.AddHostedService<MongoTvIndexHostedService>();
        services.AddHostedService<LegacyTvMigrationHostedService>();
        services.AddHostedService<MongoBootstrapHostedService>();
        services.AddHostedService<TmdbProviderCatalogHostedService>();
        if (traktEnabled
            || configuration.GetValue($"{ScrobOptions.SectionName}:{nameof(ScrobOptions.Enabled)}", true))
        {
            services.AddHostedService<TvSyncHostedService>();
        }

        return services;
    }

    private static bool IsValidWatchlistUrl(LetterboxdOptions options)
    {
        if (!Uri.TryCreate(options.WatchlistUrl, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    private static bool IsValidScrobBaseUrl(ScrobOptions options)
    {
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out Uri? uri)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return options.AllowPrivateLanHttp
            && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && IsPrivateLanHost(uri.Host);
    }

    private static bool IsPrivateLanHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out IPAddress? address))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10
                || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
                || bytes[0] == 192 && bytes[1] == 168
                || bytes[0] == 169 && bytes[1] == 254;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return (bytes[0] & 0xFE) == 0xFC
                || bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80;
        }

        return false;
    }
}
