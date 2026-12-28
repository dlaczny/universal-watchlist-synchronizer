namespace Watchlist.Infrastructure;

public sealed class SonarrOptions
{
    public const string SectionName = "Sonarr";

    public string BaseUrl { get; init; } = string.Empty;

    /// <summary>Optional. Without a key, series cannot be requested from the app.</summary>
    public string ApiKey { get; init; } = string.Empty;

    /// <summary>Optional. Without it, new series get the profile that most series in Sonarr use.</summary>
    public int? QualityProfileId { get; init; }
}
