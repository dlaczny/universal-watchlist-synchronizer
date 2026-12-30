namespace Watchlist.Infrastructure;

public sealed class TraktOptions
{
    public const string SectionName = "Trakt";

    /// <summary>Uses the connected Trakt account as the TV source instead of Scrob.</summary>
    public bool Enabled { get; init; }

    /// <summary>Saves episodes and movies that were watched in Plex to the account.</summary>
    public bool SavePlexHistory { get; init; }

    /// <summary>Saves movies from the Letterboxd diary to the account. Needs Letterboxd:DiaryUrl.</summary>
    public bool SaveLetterboxdDiary { get; init; }

    /// <summary>Copies ratings and the movie watchlist from Letterboxd to the account. Needs Letterboxd:DiaryUrl.</summary>
    public bool MirrorLetterboxd { get; init; }

    public string BaseUrl { get; init; } = "https://api.trakt.tv";

    public string AuthBaseUrl { get; init; } = "https://auth.trakt.tv";

    public string ClientId { get; init; } = string.Empty;

    /// <summary>Optional. Apps created since October 2026 have none.</summary>
    public string ClientSecret { get; init; } = string.Empty;

    public string RedirectUri { get; init; } = "urn:ietf:wg:oauth:2.0:oob";

    public TimeSpan ActivityPollInterval { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan FullSyncInterval { get; init; } = TimeSpan.FromHours(6);

    public TimeSpan MetadataRefreshInterval { get; init; } = TimeSpan.FromDays(1);

    public TimeSpan TokenRefreshSkew { get; init; } = TimeSpan.FromMinutes(5);

    public int PageSize { get; init; } = 100;
}
