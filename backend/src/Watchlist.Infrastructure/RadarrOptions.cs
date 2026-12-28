namespace Watchlist.Infrastructure;

public sealed class RadarrOptions
{
    public const string SectionName = "Radarr";

    public string BaseUrl { get; init; } = string.Empty;

    /// <summary>Optional. Without a key, movies cannot be requested from the app.</summary>
    public string ApiKey { get; init; } = string.Empty;
}
