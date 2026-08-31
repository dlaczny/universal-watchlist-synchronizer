using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TvSyncScheduleTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.Parse("2026-08-31T12:00:00Z");
    private static readonly TimeSpan FullSyncInterval = TimeSpan.FromHours(6);

    [Fact]
    public void Decide_WithoutPublishedGeneration_ReturnsScheduledFull()
    {
        TvGenerationKind? result = TvSyncSchedule.Decide(
            publishedManifest: null,
            currentFingerprint: null,
            Now,
            FullSyncInterval);

        result.Should().Be(TvGenerationKind.ScheduledFull);
    }

    [Fact]
    public void Decide_AtSixHourBoundaryWithUnchangedFingerprint_ReturnsScheduledFull()
    {
        TvGenerationManifest published = CreateManifest(Now.Subtract(FullSyncInterval));

        TvGenerationKind? result = TvSyncSchedule.Decide(
            published,
            published.SourceFingerprintAfter,
            Now,
            FullSyncInterval);

        result.Should().Be(TvGenerationKind.ScheduledFull);
    }

    [Fact]
    public void Decide_BeforeSixHoursWithChangedFingerprint_ReturnsActivityFull()
    {
        TvGenerationManifest published = CreateManifest(Now.AddHours(-1));
        ScrobTvSourceFingerprint changed = published.SourceFingerprintAfter! with
        {
            ListUpdatedAt = Now.AddMinutes(-1)
        };

        TvGenerationKind? result = TvSyncSchedule.Decide(
            published,
            changed,
            Now,
            FullSyncInterval);

        result.Should().Be(TvGenerationKind.ActivityFull);
    }

    [Fact]
    public void Decide_BeforeSixHoursWithUnchangedFingerprint_ReturnsNoRefresh()
    {
        TvGenerationManifest published = CreateManifest(Now.AddHours(-1));

        TvGenerationKind? result = TvSyncSchedule.Decide(
            published,
            published.SourceFingerprintAfter,
            Now,
            FullSyncInterval);

        result.Should().BeNull();
    }

    [Fact]
    public void Decide_FreshCapturedV2ManifestWithScrobFingerprint_ReturnsActivityFull()
    {
        TvGenerationDraft legacyDraft = TvMongoGenerationTestData.CreateDraft(
            "tv-20260831110000000-11111111111111111111111111111111",
            42,
            "Legacy",
            Now.AddHours(-1));
        TvGenerationManifest legacy = TvMongoGenerationTestData.CreateManifest(
            legacyDraft,
            publishedAt: Now.AddHours(-1));

        TvGenerationKind? result = TvSyncSchedule.Decide(
            legacy,
            Fingerprint(),
            Now,
            FullSyncInterval);

        result.Should().Be(TvGenerationKind.ActivityFull);
    }

    [Fact]
    public async Task HostedService_UsesOneStartupJitterAndFixedDelayAfterCompletedCycles()
    {
        ControlledDelay delay = new();
        FixedStartupJitter jitter = new(TimeSpan.FromSeconds(17));
        BlockingSyncService sync = new();
        TvSyncHostedService service = CreateHostedService(
            new FakeRepository(),
            new FakeScrobClient(Fingerprint()),
            sync,
            delay,
            jitter);

        await service.StartAsync(CancellationToken.None);
        await delay.WaitForCountAsync(1);
        delay.Delays.Should().Equal(TimeSpan.FromSeconds(17));
        delay.Release(0);
        await sync.WaitForCallCountAsync(1);

        delay.Delays.Should().HaveCount(1);
        sync.MaximumConcurrentCalls.Should().Be(1);
        sync.ReleaseFirstCall();
        await delay.WaitForCountAsync(2);
        delay.Delays.Should().Equal(TimeSpan.FromSeconds(17), TimeSpan.FromMinutes(5));
        jitter.CallCount.Should().Be(1);

        delay.Release(1);
        await sync.WaitForCallCountAsync(2);
        sync.MaximumConcurrentCalls.Should().Be(1);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HostedService_UnchangedFingerprint_DoesNotRequestDuplicateGeneration()
    {
        TvGenerationManifest manifest = CreateManifest(Now.AddHours(-1));
        ControlledDelay delay = new();
        RecordingSyncService sync = new();
        TvSyncHostedService service = CreateHostedService(
            new FakeRepository(new PublishedTvGeneration(manifest, [])),
            new FakeScrobClient(manifest.SourceFingerprintAfter!),
            sync,
            delay,
            new FixedStartupJitter(TimeSpan.FromSeconds(1)));

        await service.StartAsync(CancellationToken.None);
        await delay.WaitForCountAsync(1);
        delay.Release(0);
        await delay.WaitForCountAsync(2);

        sync.Kinds.Should().BeEmpty();
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HostedService_CapturedV2Generation_RequestsScrobActivityFull()
    {
        TvGenerationDraft legacyDraft = TvMongoGenerationTestData.CreateDraft(
            "tv-20260831110000000-11111111111111111111111111111111",
            42,
            "Legacy",
            Now.AddHours(-1));
        TvGenerationManifest legacy = TvMongoGenerationTestData.CreateManifest(
            legacyDraft,
            publishedAt: Now.AddHours(-1));
        ControlledDelay delay = new();
        RecordingSyncService sync = new();
        TvSyncHostedService service = CreateHostedService(
            new FakeRepository(new PublishedTvGeneration(legacy, legacyDraft.Shows)),
            new FakeScrobClient(Fingerprint()),
            sync,
            delay,
            new FixedStartupJitter(TimeSpan.FromSeconds(1)));

        await service.StartAsync(CancellationToken.None);
        await delay.WaitForCountAsync(1);
        delay.Release(0);
        await delay.WaitForCountAsync(2);

        sync.Kinds.Should().Equal(TvGenerationKind.ActivityFull);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HostedService_CancellationDuringStartupJitter_StopsWithoutSourceCall()
    {
        ControlledDelay delay = new();
        FakeScrobClient client = new(Fingerprint());
        TvSyncHostedService service = CreateHostedService(
            new FakeRepository(),
            client,
            new RecordingSyncService(),
            delay,
            new FixedStartupJitter(TimeSpan.FromSeconds(20)));

        await service.StartAsync(CancellationToken.None);
        await delay.WaitForCountAsync(1);
        await service.StopAsync(CancellationToken.None);

        client.FingerprintCallCount.Should().Be(0);
    }

    [Fact]
    public async Task HostedService_SourceFailureLogsStableRedactedCodeAndWaitsForNextInterval()
    {
        TvGenerationManifest manifest = CreateManifest(Now.AddHours(-1));
        ControlledDelay delay = new();
        RecordingLogger logger = new();
        TvSyncHostedService service = CreateHostedService(
            new FakeRepository(new PublishedTvGeneration(manifest, [])),
            new FakeScrobClient(new InvalidOperationException("secret-title")),
            new RecordingSyncService(),
            delay,
            new FixedStartupJitter(TimeSpan.FromSeconds(1)),
            logger);

        await service.StartAsync(CancellationToken.None);
        await delay.WaitForCountAsync(1);
        delay.Release(0);
        await delay.WaitForCountAsync(2);

        logger.Messages.Should().ContainSingle()
            .Which.Should().Contain("tv_sync_unexpected")
            .And.NotContain("secret-title");
        delay.Delays[1].Should().Be(TimeSpan.FromMinutes(5));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void AddWatchlistInfrastructure_RegistersOnlyStrictScrobRuntime()
    {
        IConfiguration configuration = ValidConfiguration();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddWatchlistInfrastructure(configuration);

        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IScrobTvClient)
            && descriptor.ImplementationType == typeof(ScrobTvClient));
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IScrobTvSourceCollector));
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(ITvSyncOperationCoordinator));
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(TvSyncHostedService));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(ITraktOAuthClient));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(ITraktTvClient));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(ITraktConnectionService));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(ITraktAccessTokenProvider));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(ITraktTokenProtector));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(ITraktOperationCoordinator));
        services.Should().NotContain(descriptor =>
            descriptor.ImplementationType == typeof(TraktDeviceAuthorizationHostedService)
            || descriptor.ImplementationType == typeof(DataProtectionKeyRingHostedService));

        using ServiceProvider provider = services.BuildServiceProvider();
        ScrobOptions options = provider.GetRequiredService<IOptions<ScrobOptions>>().Value;
        options.BaseUrl.Should().Be("http://192.168.50.163:7330");
        options.ListId.Should().Be(42);
        IHttpClientFactory factory = provider.GetRequiredService<IHttpClientFactory>();
        using HttpClient scrob = factory.CreateClient(ScrobTvClient.HttpClientName);
        using HttpClient traktApi = factory.CreateClient(TraktTvClient.HttpClientName);
        using HttpClient traktOAuth = factory.CreateClient(TraktOAuthClient.HttpClientName);
        scrob.BaseAddress.Should().Be(new Uri("http://192.168.50.163:7330"));
        traktApi.BaseAddress.Should().BeNull();
        traktOAuth.BaseAddress.Should().BeNull();
    }

    [Fact]
    public async Task AddWatchlistInfrastructure_InvalidScrobConfiguration_FailsValidateOnStart()
    {
        ServiceCollection services = new();
        services.AddLogging();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017",
                ["MongoDb:DatabaseName"] = "validation-tests",
                ["Letterboxd:WatchlistUrl"] = "https://example.test/watchlist"
            })
            .Build();
        services.AddWatchlistInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        Func<Task> start = async () =>
        {
            IHostedService validator = provider.GetServices<IHostedService>()
                .Single(service => service.GetType().Name.Contains("ValidationHostedService"));
            await validator.StartAsync(CancellationToken.None);
        };

        await start.Should().ThrowAsync<OptionsValidationException>()
            .WithMessage("*Scrob*");
    }

    private static TvSyncHostedService CreateHostedService(
        ITvGenerationRepository repository,
        IScrobTvClient client,
        ITvSyncService sync,
        ITvSyncDelay delay,
        ITvSyncStartupJitter jitter,
        ILogger<TvSyncHostedService>? logger = null)
    {
        return new TvSyncHostedService(
            client,
            repository,
            sync,
            new FixedTimeProvider(Now),
            Options.Create(new ScrobOptions
            {
                BaseUrl = "http://192.168.50.163:7330",
                AllowPrivateLanHttp = true,
                ApiKey = "test-api-key",
                ListId = 42,
                SourcePollInterval = TimeSpan.FromMinutes(5),
                FullSyncInterval = FullSyncInterval,
                MaximumStartupJitter = TimeSpan.FromSeconds(30)
            }),
            delay,
            jitter,
            logger ?? new RecordingLogger());
    }

    private static IConfiguration ValidConfiguration()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scrob:BaseUrl"] = "http://192.168.50.163:7330",
                ["Scrob:AllowPrivateLanHttp"] = "true",
                ["Scrob:ApiKey"] = "test-api-key",
                ["Scrob:ListId"] = "42",
                ["Scrob:SourcePollInterval"] = "00:05:00",
                ["Scrob:FullSyncInterval"] = "06:00:00",
                ["Scrob:MaximumStartupJitter"] = "00:00:30"
            })
            .Build();
    }

    private static TvGenerationManifest CreateManifest(DateTimeOffset publishedAt)
    {
        TvGenerationDraft draft = TvMongoGenerationTestData.CreateV3Draft(
            $"tv-{publishedAt:yyyyMMddHHmmssfff}-11111111111111111111111111111111",
            42,
            "Show",
            publishedAt);
        return TvGenerationManifest.CreateV3(
            draft,
            previousGenerationId: null,
            publishedAt,
            providerEnrichmentCompletedAt: publishedAt);
    }

    private static ScrobTvSourceFingerprint Fingerprint() =>
        CreateManifest(Now.AddHours(-1)).SourceFingerprintAfter!;

    private sealed class FixedTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }

    private sealed class FixedStartupJitter(TimeSpan value) : ITvSyncStartupJitter
    {
        public int CallCount { get; private set; }

        public TimeSpan GetDelay(TimeSpan maximumDelay)
        {
            CallCount++;
            value.Should().BeLessThanOrEqualTo(maximumDelay);
            return value;
        }
    }

    private sealed class ControlledDelay : ITvSyncDelay
    {
        private readonly List<TaskCompletionSource> gates = [];

        public IReadOnlyList<TimeSpan> Delays { get; private set; } = [];

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gates)
            {
                gates.Add(gate);
                Delays = Delays.Append(delay).ToArray();
            }

            cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
            return gate.Task;
        }

        public void Release(int index)
        {
            lock (gates)
            {
                gates[index].TrySetResult();
            }
        }

        public async Task WaitForCountAsync(int expected)
        {
            for (int attempt = 0; attempt < 200; attempt++)
            {
                lock (gates)
                {
                    if (gates.Count >= expected)
                    {
                        return;
                    }
                }

                await Task.Delay(5);
            }

            throw new TimeoutException($"Expected {expected} delay calls.");
        }
    }

    private sealed class FakeRepository(PublishedTvGeneration? published = null)
        : ITvGenerationRepository
    {
        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken) =>
            Task.FromResult(published);

        public Task PublishAsync(TvGenerationManifest manifest, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StageAsync(TvGenerationDraft draft, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeScrobClient : IScrobTvClient
    {
        private readonly ScrobTvSourceFingerprint? fingerprint;
        private readonly Exception? exception;

        public FakeScrobClient(ScrobTvSourceFingerprint fingerprint)
        {
            this.fingerprint = fingerprint;
        }

        public FakeScrobClient(Exception exception)
        {
            this.exception = exception;
        }

        public int FingerprintCallCount { get; private set; }

        public Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
            int listId,
            CancellationToken cancellationToken)
        {
            FingerprintCallCount++;
            return exception is null
                ? Task.FromResult(fingerprint!)
                : Task.FromException<ScrobTvSourceFingerprint>(exception);
        }

        public Task<ScrobWatchlistRead> GetWatchlistAsync(int listId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ScrobHistoryPage> GetCompletedHistoryPageAsync(
            int page,
            int pageSize,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ScrobNextUpShow>> GetNextUpAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingSyncService : ITvSyncService
    {
        public List<TvGenerationKind> Kinds { get; } = [];

        public Task<TvSyncResultDto> SyncAsync(
            TvGenerationKind kind,
            CancellationToken cancellationToken)
        {
            Kinds.Add(kind);
            return Task.FromResult(Result(kind));
        }
    }

    private sealed class BlockingSyncService : ITvSyncService
    {
        private readonly TaskCompletionSource releaseFirst =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int concurrentCalls;

        public int CallCount { get; private set; }

        public int MaximumConcurrentCalls { get; private set; }

        public void ReleaseFirstCall() => releaseFirst.TrySetResult();

        public async Task<TvSyncResultDto> SyncAsync(
            TvGenerationKind kind,
            CancellationToken cancellationToken)
        {
            CallCount++;
            int active = Interlocked.Increment(ref concurrentCalls);
            MaximumConcurrentCalls = Math.Max(MaximumConcurrentCalls, active);
            try
            {
                if (CallCount == 1)
                {
                    await releaseFirst.Task.WaitAsync(cancellationToken);
                }

                return Result(kind);
            }
            finally
            {
                Interlocked.Decrement(ref concurrentCalls);
            }
        }

        public async Task WaitForCallCountAsync(int expected)
        {
            for (int attempt = 0; attempt < 200 && CallCount < expected; attempt++)
            {
                await Task.Delay(5);
            }

            CallCount.Should().BeGreaterThanOrEqualTo(expected);
        }
    }

    private sealed class RecordingLogger : ILogger<TvSyncHostedService>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private static TvSyncResultDto Result(TvGenerationKind kind) => new(
        "completed",
        Now,
        Now,
        "generation",
        kind == TvGenerationKind.ScheduledFull ? "scheduled_full" : "activity_full",
        0,
        0,
        0,
        0,
        0,
        false,
        []);
}
