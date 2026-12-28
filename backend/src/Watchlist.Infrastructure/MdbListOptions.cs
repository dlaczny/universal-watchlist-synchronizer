namespace Watchlist.Infrastructure;

public sealed class MdbListOptions
{
    public const string SectionName = "MdbList";

    public string BaseUrl { get; init; } = "https://api.mdblist.com";

    /// <summary>Optional. Without a key, ratings come from JustWatch only.</summary>
    public string ApiKey { get; init; } = string.Empty;
}
