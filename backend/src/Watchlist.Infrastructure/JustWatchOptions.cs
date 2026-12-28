namespace Watchlist.Infrastructure;

public sealed class JustWatchOptions
{
    public const string SectionName = "JustWatch";

    public bool Enabled { get; init; } = true;

    public string GraphQlUrl { get; init; } = "https://apis.justwatch.com/graphql";

    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan CacheLifetime { get; init; } = TimeSpan.FromHours(12);

    /// <summary>How long to stop calling JustWatch after a failed request.</summary>
    public TimeSpan FailureBackoff { get; init; } = TimeSpan.FromMinutes(10);
}
