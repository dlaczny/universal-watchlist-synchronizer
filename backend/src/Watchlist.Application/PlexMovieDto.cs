namespace Watchlist.Application;

public sealed record PlexMovieDto(
    string RatingKey,
    string Title,
    int? Year,
    string LibrarySectionKey,
    string LibrarySectionTitle,
    string? PlexGuid,
    string? ImdbId,
    int? TmdbId,
    int? TvdbId,
    DateTimeOffset LastSeenAt = default,
    string? Summary = null,
    string? PosterPath = null,
    string? BackdropPath = null,
    string? ServerId = null)
{
    public IReadOnlyList<string> Genres { get; init; } = [];

    public int? RuntimeMinutes { get; init; }

    public bool Watched { get; init; }

    /// <summary>When Plex got the movie.</summary>
    public DateTimeOffset? AddedAt { get; init; }
}
