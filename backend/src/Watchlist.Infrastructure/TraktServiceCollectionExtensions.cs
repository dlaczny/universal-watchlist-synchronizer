using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

internal static class TraktServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the TV source with Trakt. Call it after the default source is registered.
    /// </summary>
    public static void AddTraktTvSource(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TraktOptions>()
            .Bind(configuration.GetSection(TraktOptions.SectionName))
            .Validate(
                options => IsHttps(options.BaseUrl) && IsHttps(options.AuthBaseUrl),
                "Trakt:BaseUrl and Trakt:AuthBaseUrl must use HTTPS.")
            .Validate(
                options => !options.Enabled || !string.IsNullOrWhiteSpace(options.ClientId),
                "Trakt:ClientId must not be empty.")
            .Validate(
                options => options.PageSize is >= 1 and <= TraktTvClient.MaximumPageSize,
                "Trakt:PageSize must be between 1 and 100.")
            .ValidateOnStart();
        if (!configuration.GetValue<bool>($"{TraktOptions.SectionName}:{nameof(TraktOptions.Enabled)}"))
        {
            return;
        }

        IConfigurationSection keyRingSection = configuration.GetSection(DataProtectionKeyRingOptions.SectionName);
        services.Configure<DataProtectionKeyRingOptions>(keyRingSection);
        DataProtectionKeyRingOptions keyRing = keyRingSection.Get<DataProtectionKeyRingOptions>() ?? new();
        services.AddDataProtection()
            .SetApplicationName(keyRing.ApplicationName)
            .PersistKeysToFileSystem(new DirectoryInfo(keyRing.KeyRingPath));
        services.AddSingleton<ITraktTokenProtector, DataProtectionTraktTokenProtector>();
        services.AddSingleton<ITraktConnectionRepository, MongoTraktConnectionRepository>();
        services.AddHttpClient(TraktOAuthClient.HttpClientName, (serviceProvider, httpClient) =>
        {
            httpClient.BaseAddress = new Uri(GetOptions(serviceProvider).AuthBaseUrl);
            httpClient.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddHttpClient(TraktTvClient.HttpClientName, (serviceProvider, httpClient) =>
        {
            // Watched shows with their episodes are slow to prepare.
            httpClient.BaseAddress = new Uri(GetOptions(serviceProvider).BaseUrl);
            httpClient.Timeout = TimeSpan.FromSeconds(100);
        });
        services.AddSingleton<ITraktOAuthClient, TraktOAuthClient>();
        services.AddSingleton<TraktTvClient>();
        services.AddSingleton<ITraktTvClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<ITraktProgressClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<ITraktHistoryClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<ITraktMovieHistoryClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<EpisodeHistoryService>();
        services.AddSingleton<MovieHistoryService>();
        services.AddSingleton<ITraktShowImportClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<ShowHistoryImportService>();
        services.AddSingleton<ITraktPersonalListClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<PersonalListService>();
        services.AddSingleton<ITraktRawClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<TraktExportService>();
        services.AddSingleton<IWatchedMoviesSource, TraktWatchedMovies>();
        services.AddSingleton<IRatedTitlesSource, TraktRatedTitles>();
        services.AddSingleton(provider => new TraktConnectionService(
            provider.GetRequiredService<ITraktConnectionRepository>(),
            provider.GetRequiredService<ITraktOAuthClient>(),
            provider.GetRequiredService<ITraktTokenProtector>(),
            provider.GetRequiredService<TimeProvider>(),
            GetOptions(provider).TokenRefreshSkew));
        services.AddSingleton<ITraktConnectionService>(provider =>
            provider.GetRequiredService<TraktConnectionService>());
        services.AddSingleton<ITraktAccessTokenProvider>(provider =>
            provider.GetRequiredService<TraktConnectionService>());
        services.AddSingleton<TraktTvSource>();
        services.AddSingleton<IScrobTvSourceCollector>(provider => provider.GetRequiredService<TraktTvSource>());
        services.AddSingleton<ITvSourceFingerprintReader>(provider => provider.GetRequiredService<TraktTvSource>());
        services.AddHostedService<DataProtectionKeyRingHostedService>();
        services.AddHostedService<TraktDeviceAuthorizationHostedService>();
        if (configuration.GetValue<bool>($"{TraktOptions.SectionName}:{nameof(TraktOptions.SavePlexHistory)}"))
        {
            services.AddSingleton<PlexMovieHistoryService>();
            services.AddHostedService<PlexHistoryHostedService>();
        }

        if (configuration.GetValue<bool>($"{TraktOptions.SectionName}:{nameof(TraktOptions.SaveLetterboxdDiary)}")
            && !string.IsNullOrWhiteSpace(
                configuration[$"{LetterboxdOptions.SectionName}:{nameof(LetterboxdOptions.DiaryUrl)}"]))
        {
            services.AddSingleton<IDiaryHistoryRepository, MongoDiaryHistoryRepository>();
            services.AddSingleton<DiaryHistoryService>();
            services.AddHostedService<DiaryHistoryHostedService>();
        }

        services.AddSingleton<ITraktMovieMirrorClient>(provider => provider.GetRequiredService<TraktTvClient>());
        services.AddSingleton<IMovieMirrorRepository, MongoMovieMirrorRepository>();
        services.AddSingleton<MovieMirrorService>();
        if (configuration.GetValue<bool>($"{TraktOptions.SectionName}:{nameof(TraktOptions.MirrorLetterboxd)}"))
        {
            services.AddHostedService<MovieMirrorHostedService>();
        }
    }

    private static TraktOptions GetOptions(IServiceProvider serviceProvider)
    {
        return serviceProvider.GetRequiredService<IOptions<TraktOptions>>().Value;
    }

    private static bool IsHttps(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps;
    }
}
