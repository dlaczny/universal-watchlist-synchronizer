package com.watchlist.tv;

import static org.junit.Assert.assertEquals;

import java.util.ArrayList;
import java.util.List;
import org.junit.Test;

public class FiltersTest {
    private final WatchlistItem alien = item(
            "alien", "Alien", 1979, List.of("Horror", "Science Fiction"), 117, "en", true, 8.5, 93, 89, 4.2);
    private final WatchlistItem lodz = item(
            "lodz", "\u0141\u00f3d\u017a", 1983, List.of("Drama"), 90, "pl", false, 6.0, null, null, null);
    private final WatchlistItem unknown = item(
            "unknown", "Zodiac", null, List.of(), null, null, null, null, null, null, null);
    private final List<WatchlistItem> items = List.of(unknown, lodz, alien);
    private final Filters filters = new Filters();

    @Test
    public void apply_withoutFilters_keepsOrder() {
        assertEquals("unknown,lodz,alien", ids());
        assertEquals(0, filters.count());
    }

    @Test
    public void apply_combinesFiltersAndTreatsMissingValuesAsNoMatch() {
        filters.genres.add("Drama");
        filters.genres.add("Horror");
        assertEquals("lodz,alien", ids());
        filters.decade = 1970;
        assertEquals("alien", ids());
        filters.runtime = 0;
        assertEquals("", ids());
        assertEquals(4, filters.count());
        filters.clear();
        assertEquals("unknown,lodz,alien", ids());
    }

    @Test
    public void apply_filtersByRatingsLanguageAndWatched() {
        filters.rottenTomatoes = 90.0;
        assertEquals("alien", ids());
        filters.clear();
        filters.letterboxd = 4.5;
        assertEquals("", ids());
        filters.clear();
        filters.imdb = 6.0;
        assertEquals("lodz,alien", ids());
        filters.clear();
        filters.language = "pl";
        assertEquals("lodz", ids());
        filters.clear();
        filters.unwatched = true;
        assertEquals("unknown,lodz", ids());
    }

    @Test
    public void apply_sorts() {
        filters.sort = Filters.Sort.TITLE;
        assertEquals("alien,lodz,unknown", ids());
        filters.sort = Filters.Sort.YEAR;
        assertEquals("lodz,alien,unknown", ids());
        filters.sort = Filters.Sort.RATING;
        assertEquals("alien,lodz,unknown", ids());
        filters.sort = Filters.Sort.SHORTEST;
        assertEquals("lodz,alien,unknown", ids());
    }

    @Test
    public void runtimeGroup_usesUpperLimits() {
        assertEquals(0, Filters.runtimeGroup(90));
        assertEquals(1, Filters.runtimeGroup(91));
        assertEquals(2, Filters.runtimeGroup(150));
        assertEquals(3, Filters.runtimeGroup(151));
    }

    private String ids() {
        List<String> ids = new ArrayList<>();
        for (WatchlistItem item : filters.apply(items)) {
            ids.add(item.id());
        }
        return String.join(",", ids);
    }

    private static WatchlistItem item(
            String id, String title, Integer year, List<String> genres, Integer runtime, String language,
            Boolean watched, Double imdb, Integer tomatoes, Integer metacritic, Double letterboxd) {
        return new WatchlistItem(
                id, "movie", "letterboxd", id, title, year, null, null, null, "released",
                "not_on_plex", "watchlist", true, true, List.of(), List.of(), "", "",
                new TitleFacts(null, genres, runtime, language, watched, imdb, tomatoes, metacritic, letterboxd, List.of()));
    }
}
