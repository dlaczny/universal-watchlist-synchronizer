package com.watchlist.tv;

import static org.junit.Assert.assertEquals;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Set;
import org.junit.Test;

public class HomeRowTest {
    @Test
    public void choose_keepsStartedSeriesThatCanBeWatchedNow() {
        List<WatchlistItem> items = List.of(
                series("old", "2026-01-01T10:00:00+00:00", true, List.of("HBO Max")),
                series("new", "2026-12-01T10:00:00+00:00", true, List.of("HBO Max")),
                series("nowhere", "2026-12-02T10:00:00+00:00", true, List.of()),
                series("notStarted", "", false, List.of("HBO Max")));

        List<String> ids = new ArrayList<>();
        for (WatchlistItem item : HomeRow.choose(items)) {
            ids.add(item.id());
        }

        assertEquals(List.of("new", "old"), ids);
    }

    @Test
    public void recent_putsTheNewestFirstUpToTheLimit() {
        List<WatchlistItem> items = new ArrayList<>();
        for (int day = 10; day < 28; day++) {
            items.add(series("s" + day, "", false, List.of(),
                    new SeriesInfo.Added("2026-12-" + day + "T10:00:00+00:00", 1, 1, 1)));
        }
        items.add(series("notInPlex", "", false, List.of("HBO Max")));

        List<WatchlistItem> recent = HomeRow.recent(items);

        assertEquals(HomeRow.LIMIT, recent.size());
        assertEquals("s27", recent.get(0).id());
    }

    @Test
    public void started_keepsTitlesThatTheAppHasAPageFor() throws Exception {
        List<StartedTitle> titles = StartedTitle.parse("["
                + "{\"mediaType\":\"tv\",\"tmdbId\":1,\"seasonNumber\":2,\"episodeNumber\":3,\"episodeTitle\":\"Pilot\","
                + "\"lastPlayedAt\":\"1970-01-01T00:00:01+00:00\",\"positionMs\":10,\"durationMs\":100},"
                + "{\"mediaType\":\"movie\",\"tmdbId\":1,\"seasonNumber\":null,\"episodeNumber\":null,\"episodeTitle\":null,"
                + "\"lastPlayedAt\":\"1970-01-01T00:00:02+00:00\",\"positionMs\":10,\"durationMs\":100}]");

        Map<String, HomeRow.Started> started =
                HomeRow.started(List.of(series("show", "", true, List.of())), titles);

        assertEquals(Set.of("show/S2E3"), started.keySet());
        assertEquals(1000, started.get("show/S2E3").title.playedAt);
        assertEquals("Pilot", started.get("show/S2E3").title.episodeTitle);
    }

    @Test
    public void publicImageUrl_leavesTheHomeServerOut() {
        assertEquals("https://image.tmdb.org/t/p/w1280/a.jpg",
                HomeRow.publicImageUrl("http://192.168.1.2:5000/api/images/tmdb/w1280/a.jpg"));
        assertEquals("https://example.com/a.jpg", HomeRow.publicImageUrl("https://example.com/a.jpg"));
    }

    @Test
    public void time_readsUtc() {
        assertEquals(1000, HomeRow.time("1970-01-01T00:00:01.123+00:00"));
        assertEquals(0, HomeRow.time(""));
    }

    private static WatchlistItem series(String id, String lastWatchedAt, boolean started, List<String> services) {
        return series(id, lastWatchedAt, started, services, null);
    }

    private static WatchlistItem series(
            String id, String lastWatchedAt, boolean started, List<String> services, SeriesInfo.Added added) {
        SeriesInfo.Episode next = new SeriesInfo.Episode(1, 2, "", "2026-01-01", false);
        SeriesInfo info = new SeriesInfo(1, 5, started ? 1 : 0, next, lastWatchedAt, started, !started, added, List.of());
        return new WatchlistItem(id, "tv", "scrob", id, id, null, null, null, null, "released", "not_on_plex",
                WatchlistItem.MEMBERSHIP_WATCHLIST, false, false, List.of(), services, "", "", TitleFacts.NONE, info);
    }
}
