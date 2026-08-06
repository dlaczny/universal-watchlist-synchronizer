namespace Watchlist.Application;

/// <summary>
/// Identifies one episode in a complete TMDB regular-season schedule.
/// </summary>
public sealed record TmdbTvEpisodeDto(
    int TmdbId,
    int SeasonNumber,
    int EpisodeNumber,
    string? Title,
    DateOnly? AirDate)
{
    public int TmdbId { get; init; } = TmdbId > 0
        ? TmdbId
        : throw new ArgumentOutOfRangeException(nameof(TmdbId));

    public int SeasonNumber { get; init; } = SeasonNumber > 0
        ? SeasonNumber
        : throw new ArgumentOutOfRangeException(nameof(SeasonNumber));

    public int EpisodeNumber { get; init; } = EpisodeNumber > 0
        ? EpisodeNumber
        : throw new ArgumentOutOfRangeException(nameof(EpisodeNumber));

    public string? Title { get; init; } = NormalizeTitle(Title);

    private static string? NormalizeTitle(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
