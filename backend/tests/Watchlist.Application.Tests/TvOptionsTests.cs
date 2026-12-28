using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TvOptionsTests
{
    [Fact]
    public void TraktOptions_Constructor_UsesExpectedDefaults()
    {
        TraktOptions options = new();

        TraktOptions.SectionName.Should().Be("Trakt");
        options.BaseUrl.Should().Be("https://api.trakt.tv");
        options.ClientId.Should().BeEmpty();
        options.ClientSecret.Should().BeEmpty();
        options.RedirectUri.Should().Be("urn:ietf:wg:oauth:2.0:oob");
        options.ActivityPollInterval.Should().Be(TimeSpan.FromMinutes(5));
        options.FullSyncInterval.Should().Be(TimeSpan.FromHours(6));
        options.MetadataRefreshInterval.Should().Be(TimeSpan.FromDays(1));
        options.TokenRefreshSkew.Should().Be(TimeSpan.FromMinutes(5));
        options.PageSize.Should().Be(100);
    }

    [Fact]
    public void TvGenerationRetentionOptions_Constructor_UsesApprovedDefaults()
    {
        TvGenerationRetentionOptions options = new();

        TvGenerationRetentionOptions.SectionName.Should().Be("TvGenerationRetention");
        options.MaxAge.Should().Be(TimeSpan.FromDays(7));
        options.MaxGenerations.Should().Be(48);
        options.OrphanGracePeriod.Should().Be(TimeSpan.FromDays(1));
    }

    [Theory]
    [InlineData("TvGenerationRetention:MaxAge", "00:00:00")]
    [InlineData("TvGenerationRetention:MaxGenerations", "0")]
    [InlineData("TvGenerationRetention:OrphanGracePeriod", "00:59:59")]
    public void AddWatchlistInfrastructure_InvalidRetentionConfiguration_IsRejected(
        string key,
        string value)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        Action resolve = () =>
            _ = provider.GetRequiredService<IOptions<TvGenerationRetentionOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void AddWatchlistInfrastructure_MinimumRetentionConfiguration_IsAccepted()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TvGenerationRetention:MaxGenerations"] = "1",
                ["TvGenerationRetention:OrphanGracePeriod"] = "01:00:00"
            })
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        TvGenerationRetentionOptions options = provider
            .GetRequiredService<IOptions<TvGenerationRetentionOptions>>()
            .Value;

        options.MaxGenerations.Should().Be(1);
        options.OrphanGracePeriod.Should().Be(TimeSpan.FromHours(1));
    }

    [Fact]
    public void AddWatchlistInfrastructure_DefaultRetentionPolicy_UsesValidatedOptions()
    {
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        TvGenerationRetentionPolicy policy = provider
            .GetRequiredService<TvGenerationRetentionPolicy>();

        policy.MaxAge.Should().Be(TimeSpan.FromDays(7));
        policy.MaxGenerations.Should().Be(48);
        policy.OrphanGracePeriod.Should().Be(TimeSpan.FromDays(1));
        provider.GetRequiredService<TvGenerationRetentionPolicy>()
            .Should().BeSameAs(policy);
    }

    [Fact]
    public void AddWatchlistInfrastructure_ConfiguredRetentionPolicy_UsesExactValues()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TvGenerationRetention:MaxAge"] = "3.00:00:00",
                ["TvGenerationRetention:MaxGenerations"] = "17",
                ["TvGenerationRetention:OrphanGracePeriod"] = "12:00:00"
            })
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        TvGenerationRetentionPolicy policy = provider
            .GetRequiredService<TvGenerationRetentionPolicy>();

        policy.MaxAge.Should().Be(TimeSpan.FromDays(3));
        policy.MaxGenerations.Should().Be(17);
        policy.OrphanGracePeriod.Should().Be(TimeSpan.FromHours(12));
    }

    [Fact]
    public void DataProtectionKeyRingOptions_Constructor_UsesExpectedDefaults()
    {
        DataProtectionKeyRingOptions options = new();

        DataProtectionKeyRingOptions.SectionName.Should().Be("DataProtection");
        options.KeyRingPath.Should().Be(".artifacts/data-protection-keys");
        options.ApplicationName.Should().Be("watchlist-api");
    }

    [Fact]
    public void TmdbOptions_Constructor_UsesPolishProviderDefaults()
    {
        TmdbOptions options = new();

        options.ProviderRegion.Should().Be("PL");
        options.OwnedProviderIds.Should().Equal(119, 1899, 1773, 283);
        options.ProviderCacheLifetime.Should().Be(TimeSpan.FromHours(24));
    }

    [Fact]
    public void AddWatchlistInfrastructure_EnvironmentStyleConfiguration_ReplacesOwnedProviderIds()
    {
        Dictionary<string, string?> environmentValues = new()
        {
            ["Tmdb__OwnedProviderIds__0"] = "8",
            ["Tmdb__OwnedProviderIds__1"] = "337",
            ["Tmdb__OwnedProviderIds__2"] = "531"
        };
        Dictionary<string, string?> configurationValues = environmentValues.ToDictionary(
            pair => pair.Key.Replace("__", ConfigurationPath.KeyDelimiter),
            pair => pair.Value);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configurationValues)
            .Build();
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        TmdbOptions options = provider.GetRequiredService<IOptions<TmdbOptions>>().Value;
        TmdbEnrichmentSettings settings = provider.GetRequiredService<TmdbEnrichmentSettings>();

        options.OwnedProviderIds.Should().Equal(8, 337, 531);
        settings.OwnedProviderIds.Should().Equal(8, 337, 531);
        settings.ProviderRegion.Should().Be("PL");
    }

    [Fact]
    public void TmdbOptions_OwnedProviderIdsAssignment_PreservesAllConfiguredIds()
    {
        TmdbOptions options = new()
        {
            OwnedProviderIds = [119, 1899, 1773, 8]
        };

        options.OwnedProviderIds.Should().Equal(119, 1899, 1773, 8);
    }

    [Fact]
    public void TmdbOptions_OwnedProviderIdsAssignment_SnapshotsCallerCollection()
    {
        List<int> providerIds = [8, 337, 531];
        TmdbOptions options = new()
        {
            OwnedProviderIds = providerIds
        };

        providerIds.Add(1899);

        options.OwnedProviderIds.Should().Equal(8, 337, 531);
    }

    [Fact]
    public void AddWatchlistInfrastructure_TvDependenciesUseSingletonSafeLifetimes()
    {
        ServiceCollection services = new();
        services.AddWatchlistInfrastructure(new ConfigurationBuilder().Build());

        services.Single(descriptor => descriptor.ServiceType == typeof(ITmdbTvMetadataClient))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor => descriptor.ServiceType == typeof(ITmdbTvEnrichmentService))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor => descriptor.ServiceType == typeof(ITmdbProviderCatalogRepository))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor => descriptor.ServiceType == typeof(ITvSyncOperationCoordinator))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Should().NotContain(descriptor =>
            descriptor.ServiceType == typeof(ITraktOperationCoordinator));
        services.Single(descriptor => descriptor.ServiceType == typeof(TvGenerationRetentionPolicy))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor => descriptor.ServiceType == typeof(TvGenerationRetentionPlanner))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor =>
                descriptor.ServiceType == typeof(ITvGenerationRetentionRepository))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor => descriptor.ServiceType == typeof(ITvGenerationRetentionService))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(descriptor => descriptor.ServiceType == typeof(ITvSyncService))
            .Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(TvSyncHostedService)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddWatchlistInfrastructure_TraktSwitchSelectsTheTvSource(bool traktEnabled)
    {
        ServiceCollection services = new();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scrob:Enabled"] = "false",
                ["Trakt:Enabled"] = traktEnabled.ToString(),
                ["Trakt:ClientId"] = "client-id"
            })
            .Build();
        services.AddWatchlistInfrastructure(configuration);

        services.Any(descriptor => descriptor.ServiceType == typeof(TraktTvSource)).Should().Be(traktEnabled);
        services.Any(descriptor => descriptor.ImplementationType == typeof(TvSyncHostedService))
            .Should().Be(traktEnabled);
        services.Any(descriptor => descriptor.ImplementationType == typeof(TraktDeviceAuthorizationHostedService))
            .Should().Be(traktEnabled);
    }
}
