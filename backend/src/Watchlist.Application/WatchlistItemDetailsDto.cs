using System.Text.Json.Serialization;

namespace Watchlist.Application;

public sealed record WatchlistItemDetailsDto(
    string Id,
    string MediaType,
    string Source,
    string SourceId,
    string Title,
    int? Year,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    string ReleaseStatus,
    string AvailabilityStatus,
    string LibraryMembership,
    bool VodReleaseKnown,
    bool ReleasedOnVod,
    IReadOnlyList<string> VodRegions,
    IReadOnlyList<string> OwnedServiceAvailability,
    DateTimeOffset AddedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> Genres,
    int? RuntimeMinutes,
    string? OriginalLanguage,
    double? TmdbVoteAverage,
    int? TmdbVoteCount,
    string PrimaryActionLabel,
    bool PrimaryActionEnabled,
    string? PrimaryActionTarget)
{
    /// <summary>
    /// Link that opens this movie in the Plex app for Android.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlexUrl { get; init; }

    /// <summary>Link that plays the next episode in Plezy.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlezyUrl { get; init; }

    public IReadOnlyList<StreamingLinkDto> StreamingLinks { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TvDetailsDto? Tv { get; init; }
}
