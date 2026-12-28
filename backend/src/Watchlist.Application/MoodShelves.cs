using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Sorts movies into moods with simple rules on genres, TMDB keywords, running time, and ratings.
/// A movie can have several moods.
/// </summary>
public static class MoodShelves
{
    private static readonly HashSet<string> DarkFuture = new(StringComparer.OrdinalIgnoreCase)
    {
        "dystopia", "post-apocalyptic future", "post-apocalyptic", "cyberpunk", "totalitarian regime",
        "end of the world", "killer robot", "alien invasion"
    };

    private static readonly HashSet<string> MindBending = new(StringComparer.OrdinalIgnoreCase)
    {
        "time travel", "time loop", "time paradox", "parallel universe", "parallel world", "multiverse",
        "alternate reality", "simulated reality", "virtual reality", "dream", "dreams",
        "surreal", "surrealism", "hallucination", "amnesia", "memory loss", "false memory",
        "unreliable narrator", "split personality", "nonlinear timeline", "plot twist", "twist ending",
        "psychological thriller", "doppelgänger"
    };

    private static readonly HashSet<string> TrueStory = new(StringComparer.OrdinalIgnoreCase)
    {
        "based on true story", "biography", "based on memoir or autobiography", "docudrama"
    };

    public static IReadOnlyList<string> Of(
        IReadOnlyList<string>? genres,
        IReadOnlyList<string> keywords,
        int? runtimeMinutes,
        MovieRatings? ratings)
    {
        bool Genre(string name) => genres?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
        bool Keyword(HashSet<string> names) => keywords.Any(names.Contains);
        double? rating = Average(ratings);
        List<string> moods = [];

        if (Genre("Science Fiction") && (Keyword(DarkFuture) || Genre("Thriller") || Genre("Horror")))
        {
            moods.Add("dark_scifi");
        }

        if (Genre("Comedy") && runtimeMinutes <= 110 && !Genre("Drama") && !Genre("Horror"))
        {
            moods.Add("light_comedy");
        }

        if (Genre("Thriller") && (Genre("Crime") || Genre("Mystery")) && rating >= 70)
        {
            moods.Add("suspense");
        }

        if (Keyword(MindBending))
        {
            moods.Add("mind_bending");
        }

        if (Keyword(TrueStory) || Genre("Biography"))
        {
            moods.Add("true_story");
        }

        if (runtimeMinutes is > 0 and <= 95 && rating >= 70)
        {
            moods.Add("short_evening");
        }

        return moods;
    }

    /// <summary>Mean of the known ratings on a scale of 0 to 100.</summary>
    private static double? Average(MovieRatings? ratings)
    {
        double?[] values = [ratings?.Imdb * 10, ratings?.RottenTomatoes, ratings?.Metacritic, ratings?.Letterboxd * 20];
        return values.Average();
    }
}
