package com.watchlist.tv;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.TimeZone;
import org.junit.Test;

public class CleanupTest {
    private static final String TITLE = "\"source\":\"x\",\"sourceId\":\"5\",\"title\":\"Title\",\"releaseStatus\":\"released\","
            + "\"availabilityStatus\":\"available_on_plex\",\"addedAt\":\"\",\"updatedAt\":\"\"";
    private static final String SHOW = "{\"id\":\"tv-tmdb-5\",\"mediaType\":\"tv\"," + TITLE
            + ",\"tv\":{\"tmdbId\":5,\"airedEpisodes\":1,\"completedEpisodes\":1}}";
    private static final String MOVIE = "{\"id\":\"movie-7\",\"mediaType\":\"movie\",\"tmdbId\":7," + TITLE + "}";

    @Test
    public void parse_showsEachTitleOnceWithItsFirstDate() throws Exception {
        Cleanup cleanup = Cleanup.parse("{\"kept\":[\"movie:7\"],\"scheduled\":["
                + scheduled("series:5", "2027-01-06T12:00:00+00:00", SHOW) + ","
                + scheduled("series:5", "2027-01-05T12:00:00+00:00", SHOW) + ","
                + scheduled("movie:8", "2027-01-05T12:00:00+00:00", "null") + "]}", "http://home");
        WatchlistItem movie = WatchlistApiClient.parseItems("[" + MOVIE + "]").get(0);

        assertEquals(1, cleanup.items.size());
        WatchlistItem show = cleanup.items.get(0);
        assertEquals("series:5", Cleanup.key(show));
        assertEquals(HomeRow.time("2027-01-05T12:00:00"), cleanup.removeAt(show));
        assertTrue(cleanup.isKept(movie));
        assertEquals(0, cleanup.removeAt(movie));

        cleanup.setKept(show, true);
        assertEquals(0, cleanup.removeAt(show));
        cleanup.setKept(movie, false);
        assertFalse(cleanup.isKept(movie));
    }

    @Test
    public void parse_keepsTheOrderAndListsEpisodesByDay() throws Exception {
        Cleanup cleanup = Cleanup.parse("{\"kept\":[],\"scheduled\":["
                + episode("S3E2", "2027-01-05T22:30:00+00:00") + ","
                + scheduled("movie:7", "2027-01-05T22:40:00+00:00", MOVIE) + ","
                + episode("S3E4E5", "2027-01-05T23:30:00+00:00") + ","
                + episode("S3E3", "2027-01-05T23:10:00+00:00") + ","
                + episode("S4E1", "2027-01-05T23:40:00+00:00") + "]}", "http://home");
        WatchlistItem show = cleanup.items.get(0);

        assertEquals("series:5", Cleanup.key(show));
        assertEquals("movie:7", Cleanup.key(cleanup.items.get(1)));
        Map<Long, String> days = cleanup.episodesByDay(show, TimeZone.getTimeZone("GMT+1"));
        assertEquals(List.of("S3E2", "S3E3\u2013E5, S4E1"), new ArrayList<>(days.values()));
        assertEquals(
                List.of(HomeRow.time("2027-01-05T22:30:00"), HomeRow.time("2027-01-05T23:10:00")),
                new ArrayList<>(days.keySet()));
        assertTrue(cleanup.episodesByDay(cleanup.items.get(1), TimeZone.getTimeZone("UTC")).isEmpty());
    }

    private static String episode(String number, String removeAt) {
        return scheduled("series:5", removeAt, SHOW).replace("{\"keepKey\"", "{\"title\":\"Title " + number + "\",\"keepKey\"");
    }

    private static String scheduled(String key, String removeAt, String item) {
        return "{\"keepKey\":\"" + key + "\",\"removeAt\":\"" + removeAt + "\",\"item\":" + item + "}";
    }
}
