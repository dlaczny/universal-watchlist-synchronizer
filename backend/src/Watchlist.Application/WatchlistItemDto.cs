using System.Text.Json.Serialization;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Read model returned by the application query service.
/// </summary>
public sealed record WatchlistItemDto(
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
    DateTimeOffset UpdatedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TmdbId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Genres { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RuntimeMinutes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalLanguage { get; init; }

    /// <summary>Whether the owner of the Plex token has watched the movie. Null outside the library.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Watched { get; init; }

    /// <summary>When Plex got the movie. Series have it in <see cref="TvBrowseDto.LibraryAdded"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LibraryAddedAt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovieRatings? Ratings { get; init; }

    /// <summary>Keys of the mood shelves, for example dark_scifi.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Moods { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovieSagaDto? Saga { get; init; }

    /// <summary>Present only in streaming search results that are not on the watchlist.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StreamingLinkDto>? StreamingLinks { get; init; }

    /// <summary>Every service with the title, also those that the user does not have. Only in popular titles.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MarketOffers? Offers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TvBrowseDto? Tv { get; init; }
}
