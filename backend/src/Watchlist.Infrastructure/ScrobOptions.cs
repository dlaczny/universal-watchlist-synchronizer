namespace Watchlist.Infrastructure;

public sealed class ScrobOptions
{
    public const string SectionName = "Scrob";

    /// <summary>
    /// Turns the TV source off, so movies can run without a Scrob server.
    /// </summary>
    public bool Enabled { get; init; } = true;

    public string BaseUrl { get; init; } = "https://scrob.example.invalid";

    public bool AllowPrivateLanHttp { get; init; }

    public int ListId { get; init; }

    public string ApiKey { get; init; } = string.Empty;

    public TimeSpan SourcePollInterval { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan FullSyncInterval { get; init; } = TimeSpan.FromHours(6);

    public TimeSpan MaximumStartupJitter { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public int HistoryPageSize { get; init; } = 100;

    public int MaximumHistoryPages { get; init; } = 1_000;

    public int MaximumHistoryItems { get; init; } = 100_000;

    public int MaximumNextUpItems { get; init; } = 10_000;

    public int MaximumResponseBytes { get; init; } = 16 * 1024 * 1024;
}
