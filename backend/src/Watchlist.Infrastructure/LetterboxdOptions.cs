namespace Watchlist.Infrastructure;

public sealed class LetterboxdOptions
{
    public const string SectionName = "Letterboxd";

    public string WatchlistUrl { get; init; } = string.Empty;

    /// <summary>Optional. Public feed with the dates of watched movies.</summary>
    public string DiaryUrl { get; init; } = string.Empty;
}
