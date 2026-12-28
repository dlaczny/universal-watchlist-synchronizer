using Watchlist.Domain;

namespace Watchlist.Application;

public sealed record TmdbMovieMetadataUpdate(
    int? TmdbId,
    string? ImdbId,
    string? TmdbTitle,
    string? OriginalTitle,
    string? Overview,
    string? ReleaseDate,
    IReadOnlyList<string> Genres,
    int? RuntimeMinutes,
    string? OriginalLanguage,
    double? TmdbVoteAverage,
    int? TmdbVoteCount,
    string? PosterPath,
    string? BackdropPath,
    string? PosterUrl,
    string? BackdropUrl,
    TmdbMovieProviderDataDto Providers,
    IReadOnlyList<string> OwnedServiceAvailability,
    bool ReleasedOnVod,
    IReadOnlyList<string> VodRegions,
    DateTimeOffset UpdatedAt,
    string MetadataStatus,
    string? MetadataError)
{
    /// <summary>Owned-service links, or <see langword="null"/> to keep the stored ones.</summary>
    public IReadOnlyList<StreamingLink>? StreamingLinks { get; init; }
}
