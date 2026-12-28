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
        assertEquals("none,hbo,both", ids(Catalog.filter(items, Catalog.FILTER_ALL)));
        assertEquals("hbo,both", ids(Catalog.filter(items, Catalog.FILTER_STREAMING)));
        assertEquals("hbo,both,plex", ids(Catalog.filter(items, Catalog.FILTER_AVAILABLE)));
        assertEquals("both", ids(Catalog.filter(items, Catalog.PRIME)));
        assertEquals("plex,both", ids(Catalog.filter(items, Catalog.PLEX)));
        assertEquals("plex", ids(Catalog.filter(items, Catalog.FILTER_PLEX_ONLY)));
        assertEquals("none", ids(Catalog.filter(items, Catalog.FILTER_UNAVAILABLE)));
    }

    @Test
    public void filters_leavesOutServicesWithoutTitles() {
        assertEquals(
                List.of(Catalog.FILTER_AVAILABLE, Catalog.FILTER_STREAMING, Catalog.HBO, Catalog.PRIME, Catalog.PLEX,
                        Catalog.FILTER_PLEX_ONLY, Catalog.FILTER_ALL, Catalog.FILTER_UNAVAILABLE),
                Catalog.filters(items));
        assertEquals(
                List.of(Catalog.SKYSHOWTIME, "netflix"),
                Catalog.streamingServices(List.of(item("n", "N", 2000, "not_on_plex", "watchlist", "Netflix", "SkyShowtime"))));
    }

    @Test
    public void titlesLosingEveryService_countsOnlyTitlesOutsidePlex() {
        StreamingService hbo = new StreamingService(1899, "HBO Max", true);
        StreamingService prime = new StreamingService(119, "Amazon Prime Video", false);
        assertEquals(0, Catalog.titlesLosingEveryService(items, List.of(hbo, prime)));
        hbo.selected = false;
        assertEquals(1, Catalog.titlesLosingEveryService(items, List.of(hbo, prime)));
    }

    @Test
    public void merge_keepsLocalOrderAndSkipsKnownTitles() {
        assertEquals("hbo,both,none", ids(Catalog.merge(List.of(onHbo, onBoth), List.of(onBoth, nowhere))));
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

    @Test
    public void series_followMoviesAndNeverCountAsDownloads() {
        WatchlistItem missing = series("missing");
        WatchlistItem onService = series("series", "HBO Max");
        List<WatchlistItem> mixed = List.of(missing, onService, onHbo, nowhere);
        assertEquals("hbo,series", ids(Catalog.filter(mixed, Catalog.FILTER_AVAILABLE)));
        assertEquals("series,missing", ids(Catalog.filter(mixed, Catalog.FILTER_SERIES)));
        assertEquals("hbo,none,missing,series", ids(Catalog.filter(mixed, Catalog.FILTER_ALL)));
        assertEquals("missing,series", ids(new BrowseTab(true).of(mixed)));
        assertEquals("hbo,none", ids(new BrowseTab(false).of(mixed)));
        assertEquals(1, Catalog.titlesLosingEveryService(
                mixed, List.of(new StreamingService(1899, "HBO Max", false))));
    }

    private static WatchlistItem series(String id, String... services) {
        return new WatchlistItem(
                id, "tv", "scrob", id, id, 2014, "Overview", null, null, "released",
                "unknown_match", "watchlist", false, false, List.of(), List.of(services), "", "");
    }

    @Test
    public void sagas_areOrderedByReleaseDate() {
        List<WatchlistItem> films = List.of(
                themed("3", "available_on_plex", false, "1964-09-18", "x"),
                themed("1", "available_on_plex", true, "1962-10-07", "x"),
                themed("2", "not_on_plex", null, "1963-10-10", "x"));
        assertEquals(List.of("saga:645"), Catalog.sagas(films));
        assertEquals("1,2,3", ids(Catalog.filter(films, "saga:645")));
        assertEquals("James Bond", Catalog.sagaName(films, "saga:645"));
        assertEquals(List.of(), Catalog.sagas(films.subList(0, 1)));
    }

    @Test
    public void moods_showOnlyWatchableUnwatchedTitles() {
        List<WatchlistItem> films = new ArrayList<>(List.of(
                themed("1", "available_on_plex", false, null, "suspense"),
                themed("2", "available_on_plex", true, null, "suspense"),
                themed("3", "not_on_plex", null, null, "suspense"),
                themed("4", "available_on_plex", false, null, "suspense")));
        assertEquals("1,4", ids(Catalog.filter(films, "mood:suspense")));
        assertEquals(List.of(), Catalog.moods(films));
        films.add(themed("5", "available_on_plex", null, null, "suspense"));
        assertEquals(List.of("mood:suspense"), Catalog.moods(films));
    }

    private static WatchlistItem themed(
            String id, String availability, Boolean watched, String releaseDate, String mood) {
        return new WatchlistItem(
                id, "movie", "letterboxd", id, id, 2000, "Overview", null, null, "released",
                availability, "watchlist", true, true, List.of(), List.of(), "", "",
                new TitleFacts(null, List.of(), null, null, watched, null, null, null, null, List.of(),
                        List.of(mood), 645, "James Bond", releaseDate, null));
    }

    private static WatchlistItem item(
            String id, String title, int year, String availability, String membership, String... services) {
        return new WatchlistItem(
                id, "movie", "letterboxd", id, title, year, "Overview", null, "http://image", "released",
                availability, membership, true, true, List.of(), List.of(services), "", "");
    }
}
