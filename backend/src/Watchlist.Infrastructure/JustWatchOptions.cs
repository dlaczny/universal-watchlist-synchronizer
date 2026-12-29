namespace Watchlist.Infrastructure;

public sealed class JustWatchOptions
{
    public const string SectionName = "JustWatch";

    public bool Enabled { get; init; } = true;

    public string GraphQlUrl { get; init; } = "https://apis.justwatch.com/graphql";

    /// <summary>Language of titles and descriptions in streaming search.</summary>
    public string Language { get; init; } = "pl";

    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan CacheLifetime { get; init; } = TimeSpan.FromHours(12);

    /// <summary>How long the popular titles are kept.</summary>
    public TimeSpan PopularLifetime { get; init; } = TimeSpan.FromHours(3);

    /// <summary>How long to stop calling JustWatch after a failed request.</summary>
    public TimeSpan FailureBackoff { get; init; } = TimeSpan.FromMinutes(10);
}
