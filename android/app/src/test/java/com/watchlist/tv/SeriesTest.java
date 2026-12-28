package com.watchlist.tv;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import java.util.ArrayList;
import java.util.List;
import org.junit.Test;

public class SeriesTest {
    private static final String TITLE = "\"id\":\"tv-tmdb-5\",\"mediaType\":\"tv\",\"source\":\"scrob\",\"sourceId\":\"5\","
            + "\"title\":\"Show\",\"releaseStatus\":\"released\",\"availabilityStatus\":\"available_on_plex\","
            + "\"addedAt\":\"\",\"updatedAt\":\"\"";
    private static final String NEXT = "{\"tmdbEpisodeId\":9,\"seasonNumber\":2,\"episodeNumber\":3,"
            + "\"title\":\"Pilot\",\"airedAt\":\"2020-02-03T00:00:00+00:00\",\"watched\":false,\"watchedAt\":null}";

    @Test
    public void parseItems_readsProgress() throws Exception {
        WatchlistItem item = WatchlistApiClient.parseItems("[{" + TITLE + ",\"tv\":{\"tmdbId\":5,"
                + "\"airedEpisodes\":20,\"completedEpisodes\":12,\"nextEpisode\":" + NEXT
                + ",\"lastWatchedAt\":\"2026-01-02T00:00:00+00:00\"}}]").get(0);

        assertEquals("S2E3  \u2022  Pilot", item.series().next.label());
        assertEquals(12, item.series().watchedEpisodes);
        assertTrue(item.series().isStarted());
    }

    @Test
    public void parseItemDetails_readsSeasonsAndEpisodeLink() throws Exception {
        WatchlistItemDetails details = WatchlistApiClient.parseItemDetails("{" + TITLE
                + ",\"plezyUrl\":\"plezy://play?server=s&id=7\",\"tv\":{\"tmdbId\":5,\"nextEpisode\":null,\"seasons\":["
                + "{\"seasonNumber\":0,\"airedEpisodes\":1,\"episodes\":[" + NEXT + "]},"
                + "{\"seasonNumber\":2,\"airedEpisodes\":3,\"completedEpisodes\":1,\"episodes\":[" + NEXT + "]},"
                + "{\"seasonNumber\":3,\"airedEpisodes\":0,\"episodes\":[" + NEXT + "]}]}}");

        assertEquals(2, details.series().seasons.size());
        assertEquals(2, details.series().currentSeason().number);
        assertEquals("2020-02-03", details.series().seasons.get(0).episodes.get(0).airDate);
        assertNull(details.series().next);
        assertTrue(details.canPlayInPlezy());
        assertEquals("plezy://play?server=s&id=7", details.plezyUrl());
    }

    @Test
    public void seasonDownloads_readsPreviewAndErrors() throws Exception {
        SeasonDownloads downloads = SeasonDownloads.parse("{\"inSonarr\":true,\"seasons\":[{\"seasonNumber\":1,"
                + "\"monitored\":true,\"downloadedEpisodes\":2,\"totalEpisodes\":8,\"complete\":false}]}");
        assertEquals(SeasonDownloads.READY, downloads.status);
        assertEquals(2, downloads.season(1).downloadedEpisodes);
        assertNull(downloads.season(2));
        assertEquals("not_configured", SeasonDownloads.parse("{\"status\":\"not_configured\"}").status);
    }

    @Test
    public void catalog_keepsFilmsAndSeriesApart() {
        WatchlistItem film = item("film", null, "HBO Max");
        WatchlistItem older = item("older", series(3, "2025-01-01"), "HBO Max");
        WatchlistItem newer = item("newer", series(3, "2026-01-01"));
        WatchlistItem hidden = item("hidden", series(0, ""));
        WatchlistItem ready = item("ready", series(0, ""), "Netflix");
        List<WatchlistItem> items = List.of(hidden, older, film, newer, ready);

        assertEquals("film", ids(items, Catalog.FILTER_ALL));
        assertEquals("film", ids(items, Catalog.HBO));
        assertEquals("newer,older", ids(items, Catalog.SERIES_CONTINUE));
        assertEquals("ready,hidden", ids(items, Catalog.SERIES_NEW));
        assertEquals(
                List.of(Catalog.FILTER_ALL, Catalog.SERIES_CONTINUE, Catalog.SERIES_NEW, Catalog.FILTER_STREAMING, Catalog.HBO),
                Catalog.filters(items));
        assertEquals(1, Catalog.titlesLosingEveryService(items, List.of()));
        assertFalse(Catalog.search(items, "newer").isEmpty());
    }

    private static String ids(List<WatchlistItem> items, String filter) {
        List<String> ids = new ArrayList<>();
        for (WatchlistItem item : Catalog.filter(items, filter)) {
            ids.add(item.id());
        }
        return String.join(",", ids);
    }

    private static SeriesInfo series(int watched, String lastWatchedAt) {
        return new SeriesInfo(1, 10, watched, null, lastWatchedAt, List.of());
    }

    private static WatchlistItem item(String id, SeriesInfo series, String... services) {
        return new WatchlistItem(
                id, series == null ? "movie" : "tv", "scrob", id, id, 2000, "Overview", null, null, "released",
                "unknown_match", "watchlist", true, true, List.of(), List.of(services), "", "", TitleFacts.NONE, series);
    }
}
