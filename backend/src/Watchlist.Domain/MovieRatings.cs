namespace Watchlist.Domain;

/// <summary>
/// Ratings of one movie. A missing value means that the source has none.
/// </summary>
/// <param name="Imdb">0 to 10.</param>
/// <param name="RottenTomatoes">Critics score, 0 to 100.</param>
/// <param name="Metacritic">Metascore, 0 to 100.</param>
/// <param name="Letterboxd">0 to 5.</param>
public sealed record MovieRatings(
    double? Imdb,
    int? RottenTomatoes,
    int? Metacritic,
    double? Letterboxd)
{
    public static readonly MovieRatings None = new(null, null, null, null);

    /// <summary>Keeps older values where the newer reading has none.</summary>
    public MovieRatings WithFallback(MovieRatings older)
    {
        return new MovieRatings(
            Imdb ?? older.Imdb,
            RottenTomatoes ?? older.RottenTomatoes,
            Metacritic ?? older.Metacritic,
            Letterboxd ?? older.Letterboxd);
    }
}
