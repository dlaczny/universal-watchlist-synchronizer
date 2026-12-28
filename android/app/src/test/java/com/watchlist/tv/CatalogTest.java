package com.watchlist.tv;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNotEquals;
import static org.junit.Assert.assertNull;

import java.util.ArrayList;
import java.util.List;
import org.junit.Test;

public class CatalogTest {
    private final WatchlistItem onHbo = item("hbo", "\u0141\u00f3d\u017a", 1990, "not_on_plex", "watchlist", "HBO Max");
    private final WatchlistItem onBoth = item("both", "Alien", 1979, "available_on_plex", "watchlist_and_plex", "Max", "Amazon Prime Video");
    private final WatchlistItem plexOnly = item("plex", "The Alien Saga", 2002, "available_on_plex", "plex_only", "plex");
    private final WatchlistItem nowhere = item("none", "Zodiac", 2007, "not_on_plex", "watchlist");
    private final List<WatchlistItem> items = List.of(nowhere, plexOnly, onHbo, onBoth);

    @Test
    public void services_putsPlexFirstAndMergesProviderNames() {
        assertEquals(List.of(Catalog.PLEX, Catalog.HBO, Catalog.PRIME), Catalog.services(onBoth));
        assertEquals(List.of(Catalog.PLEX), Catalog.services(plexOnly));
        assertEquals(List.of(), Catalog.services(nowhere));
    }

    @Test
    public void filter_selectsTitlesInSourceOrder() {
        assertEquals("none,hbo,both", ids(Catalog.filter(items, Catalog.FILTER_ALL, false)));
        assertEquals("hbo,both", ids(Catalog.filter(items, Catalog.FILTER_STREAMING, false)));
        assertEquals("both", ids(Catalog.filter(items, Catalog.PRIME, false)));
        assertEquals("plex,both", ids(Catalog.filter(items, Catalog.PLEX, false)));
        assertEquals("plex", ids(Catalog.filter(items, Catalog.FILTER_PLEX_ONLY, false)));
        assertEquals("none", ids(Catalog.filter(items, Catalog.FILTER_UNAVAILABLE, false)));
    }

    @Test
    public void filter_whenAlphabetical_ignoresPolishMarks() {
        assertEquals("both,hbo,none", ids(Catalog.filter(items, Catalog.FILTER_ALL, true)));
    }

    @Test
    public void search_ignoresCaseAndMarksAndPutsTitleStartFirst() {
        assertEquals("both,plex", ids(Catalog.search(items, " ALIEN ")));
        assertEquals("hbo", ids(Catalog.search(items, "lodz")));
        assertEquals("plex", ids(Catalog.search(items, "saga alien")));
        assertEquals("none", ids(Catalog.search(items, "zodiac 2007")));
        assertEquals("", ids(Catalog.search(items, "  ")));
        assertEquals("", ids(Catalog.search(items, "matrix")));
    }

    @Test
    public void pickForDay_changesDailyAndSkipsUnavailableTitles() {
        assertNotEquals(Catalog.pickForDay(items, 20000), Catalog.pickForDay(items, 20001));
        assertEquals(Catalog.pickForDay(items, 20000), Catalog.pickForDay(items, 20000));
        assertNull(Catalog.pickForDay(List.of(nowhere, plexOnly), 20000));
    }

    private static String ids(List<WatchlistItem> list) {
        List<String> ids = new ArrayList<>();
        for (WatchlistItem item : list) {
            ids.add(item.id());
        }
        return String.join(",", ids);
    }

    private static WatchlistItem item(
            String id, String title, int year, String availability, String membership, String... services) {
        return new WatchlistItem(
                id, "movie", "letterboxd", id, title, year, "Overview", null, "http://image", "released",
                availability, membership, true, true, List.of(), List.of(services), "", "");
    }
}
