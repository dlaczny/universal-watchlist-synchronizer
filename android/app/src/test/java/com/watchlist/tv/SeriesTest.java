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
    public void seasonToOffer_comesNearTheEndOfASeason() {
        SeriesInfo.Episode seen = new SeriesInfo.Episode(1, 1, "", "2026-01-01", true);
        SeriesInfo.Episode left = new SeriesInfo.Episode(1, 2, "", "2026-01-08", false);
        SeriesInfo.Episode later = new SeriesInfo.Episode(2, 1, "", "2026-02-01", false);
        List<SeriesInfo.Season> seasons = List.of(
                new SeriesInfo.Season(1, 2, 1, List.of(seen, left)),
                new SeriesInfo.Season(2, 1, 0, List.of(later)));

        assertEquals(2, new SeriesInfo(1, 3, 1, left, "", true, false, null, seasons).seasonToOffer("2026-12-28"));
        assertEquals(2, new SeriesInfo(1, 3, 2, later, "", true, false, null, seasons).seasonToOffer("2026-12-28"));
        assertEquals(0, new SeriesInfo(1, 3, 0, left, "", false, true, null, seasons).seasonToOffer("2026-12-28"));
    }

    @Test
    public void seasonDownloads_offerOnlyAllowedMissingSeasons() throws Exception {
        SeasonDownloads downloads = SeasonDownloads.parse("{\"maxSeason\":2,\"estimatedEpisodeBytes\":1500000000,\"seasons\":["
                + "{\"seasonNumber\":1,\"monitored\":true,\"complete\":false},"
                + "{\"seasonNumber\":2,\"downloadedEpisodes\":2,\"complete\":false},"
                + "{\"seasonNumber\":3,\"complete\":false}]}");

        assertFalse(downloads.canOffer(1));
        assertTrue(downloads.canOffer(2));
        assertFalse(downloads.canOffer(3));
        assertEquals(12, downloads.missingGigabytes(2, 10));
    }

    @Test
    public void unwatched_leavesOutWatchedAndFutureEpisodes() {
        SeriesInfo.Episode seen = new SeriesInfo.Episode(1, 1, "", "2026-01-01", true);
        SeriesInfo.Episode missed = new SeriesInfo.Episode(1, 2, "", "2026-01-08", false);
        SeriesInfo.Episode current = new SeriesInfo.Episode(2, 1, "", "2026-12-28", false);
        SeriesInfo.Episode future = new SeriesInfo.Episode(2, 2, "", "2026-12-29", false);
        SeriesInfo info = new SeriesInfo(1, 3, 1, missed, "", true, false, null, List.of(
                new SeriesInfo.Season(1, 2, 1, List.of(seen, missed)),
                new SeriesInfo.Season(2, 1, 0, List.of(current, future))));

        assertEquals(List.of(missed), info.unwatchedUpTo(missed, "2026-12-28"));
        assertEquals(List.of(missed, current), info.unwatchedUpTo(future, "2026-12-28"));
        assertEquals(List.of(current), SeriesInfo.unwatched(info.seasons.get(1), "2026-12-28"));
    }

    @Test
    public void watchedChange_sendsAndReadsEpisodes() throws Exception {
        SeriesInfo.Episode episode = new SeriesInfo.Episode(2, 4, "Title", "", false);
        assertEquals(4, WatchedChange.request(7, List.of(episode)).getJSONArray("episodes").getJSONObject(0).getInt("number"));

        WatchedChange change = WatchedChange.parse(
                "{\"status\":\"saved\",\"episodes\":[{\"seasonNumber\":2,\"number\":4}]}");
        assertTrue(change.isSaved());
        assertEquals("S2E4", change.episodes.get(0).code());
        assertFalse(WatchedChange.parse("{\"status\":\"unavailable\",\"episodes\":[]}").isSaved());
    }

    @Test
    public void pendingEpisode_isAskedOnlyAfterARealVisit() {
        assertFalse(PendingEpisode.isWorthAsking(60_000));
        assertTrue(PendingEpisode.isWorthAsking(45 * 60_000));
        assertFalse(PendingEpisode.isWorthAsking(24 * 60 * 60_000L));
    }

    @Test
    public void parseItems_readsProgress() throws Exception {
        WatchlistItem item = WatchlistApiClient.parseItems("[{" + TITLE + ",\"tv\":{\"tmdbId\":5,"
                + "\"sourceMembership\":{\"scrobWatchlist\":false,\"scrobNextUp\":true},"
                + "\"libraryAdded\":{\"addedAt\":\"2026-01-03\",\"seasonNumber\":2,\"episodeNumber\":3,\"episodeCount\":1},"
                + "\"airedEpisodes\":20,\"completedEpisodes\":12,\"nextEpisode\":" + NEXT
                + ",\"lastWatchedAt\":\"2026-01-02T00:00:00+00:00\"}}]").get(0);

        assertEquals("S2E3  \u2022  Pilot", item.series().next.label());
        assertEquals(12, item.series().watchedEpisodes);
        assertTrue(item.series().isListed());
        assertEquals(3, item.series().added.episode);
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
        WatchlistItem older = item("older", series(true, false, "2025-01-01"), "HBO Max");
        WatchlistItem newer = item("newer", series(true, true, "2026-01-01"));
        WatchlistItem missing = item("missing", series(false, true, ""));
        WatchlistItem ready = item("ready", series(false, true, ""), "Netflix");
        WatchlistItem dropped = item("dropped", series(false, false, "2026-02-01"), "Netflix");
        List<WatchlistItem> items = List.of(missing, older, film, newer, dropped, ready);

        assertEquals("film", ids(items, Catalog.FILTER_ALL));
        assertEquals("film", ids(items, Catalog.HBO));
        assertEquals("newer,older,ready,missing", ids(items, Catalog.SERIES));
        assertEquals("newer,older", ids(items, Catalog.SERIES_CONTINUE));
        assertEquals("newer,ready,missing", ids(items, Catalog.SERIES_WATCHLIST));
        assertEquals("older,ready", ids(items, Catalog.SERIES_AVAILABLE));
        assertEquals("newer,missing", ids(items, Catalog.SERIES_UNAVAILABLE));
        assertEquals(
                List.of(Catalog.SERIES_AVAILABLE, Catalog.SERIES_CONTINUE, Catalog.SERIES_WATCHLIST, Catalog.SERIES,
                        Catalog.SERIES_UNAVAILABLE),
                new BrowseTab(true).sources(items));
        assertEquals(List.of(Catalog.FILTER_AVAILABLE, Catalog.FILTER_STREAMING, Catalog.HBO, Catalog.FILTER_ALL), Catalog.filters(items));
        assertEquals(1, Catalog.titlesLosingEveryService(items, List.of()));
        assertFalse(Catalog.search(items, "dropped").isEmpty());
        assertFalse(Catalog.search(items, "newer").isEmpty());
    }

    @Test
    public void recent_mixesFilmsAndSeriesNewestFirst() throws Exception {
        List<WatchlistItem> items = WatchlistApiClient.parseItems("[" + title("old", "movie",
                "\"libraryAddedAt\":\"2026-12-01T10:00:00+00:00\"") + "," + title("never", "movie", "\"year\":2000")
                + "," + title("show", "tv", "\"tv\":{\"tmdbId\":1,\"libraryAdded\":{\"addedAt\":"
                + "\"2026-12-05T10:00:00+00:00\",\"seasonNumber\":2,\"episodeNumber\":4,\"episodeCount\":1}}")
                + "," + title("new", "movie", "\"libraryAddedAt\":\"2026-12-28T10:00:00+00:00\"") + "]");

        assertEquals("new,show,old", ids(items, Catalog.FILTER_RECENT));
        assertTrue(items.get(2).series().added.isSingleEpisode());
    }

    private static String title(String id, String mediaType, String extra) {
        return "{\"id\":\"" + id + "\",\"mediaType\":\"" + mediaType + "\",\"source\":\"plex\",\"sourceId\":\"1\","
                + "\"title\":\"T\",\"releaseStatus\":\"released\",\"availabilityStatus\":\"available_on_plex\","
                + "\"addedAt\":\"\",\"updatedAt\":\"\"," + extra + "}";
    }

    private static String ids(List<WatchlistItem> items, String filter) {
        List<String> ids = new ArrayList<>();
        for (WatchlistItem item : Catalog.filter(items, filter)) {
            ids.add(item.id());
        }
        return String.join(",", ids);
    }

    private static SeriesInfo series(boolean inProgress, boolean onWatchlist, String lastWatchedAt) {
        return new SeriesInfo(1, 10, 3, null, lastWatchedAt, inProgress, onWatchlist, null, List.of());
    }

    private static WatchlistItem item(String id, SeriesInfo series, String... services) {
        return new WatchlistItem(
                id, series == null ? "movie" : "tv", "scrob", id, id, 2000, "Overview", null, null, "released",
                "unknown_match", "watchlist", true, true, List.of(), List.of(services), "", "", TitleFacts.NONE, series);
    }
}
