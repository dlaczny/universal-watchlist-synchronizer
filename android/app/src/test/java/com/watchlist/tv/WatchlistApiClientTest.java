package com.watchlist.tv;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import java.util.List;
import org.junit.Test;

public class WatchlistApiClientTest {
    @Test
    public void parseItems_parsesBackendWatchlistJson() throws Exception {
        String json = "[{"
                + "\"id\":\"movie-dune-part-two\","
                + "\"mediaType\":\"movie\","
                + "\"source\":\"letterboxd\","
                + "\"sourceId\":\"letterboxd-dune-part-two\","
                + "\"title\":\"Dune: Part Two\","
                + "\"year\":2024,"
                + "\"overview\":\"Overview\","
                + "\"posterUrl\":\"https://image.example/poster.jpg\","
                + "\"backdropUrl\":\"https://image.example/backdrop.jpg\","
                + "\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"available_on_plex\","
                + "\"vodReleaseKnown\":true,"
                + "\"releasedOnVod\":true,"
                + "\"vodRegions\":[\"PL\",\"US\"],"
                + "\"ownedServiceAvailability\":[\"Amazon Prime Video\",\"Max\"],"
                + "\"addedAt\":\"2026-05-24T10:00:00+02:00\","
                + "\"updatedAt\":\"2026-05-25T10:00:00+02:00\""
                + "}]";

        List<WatchlistItem> items = WatchlistApiClient.parseItems(json);

        assertEquals(1, items.size());
        WatchlistItem item = items.get(0);
        assertEquals("movie-dune-part-two", item.id());
        assertEquals("movie", item.mediaType());
        assertEquals("Dune: Part Two", item.title());
        assertEquals("available_on_plex", item.availabilityStatus());
        assertEquals(true, item.vodReleaseKnown());
        assertEquals(true, item.releasedOnVod());
        assertEquals("PL", item.vodRegions().get(0));
        assertEquals("US", item.vodRegions().get(1));
        assertEquals("Amazon Prime Video", item.ownedServiceAvailability().get(0));
        assertEquals("Max", item.ownedServiceAvailability().get(1));
    }

    @Test
    public void parseItems_parsesFactsRatingsAndLinks() throws Exception {
        String json = "[{\"id\":\"vod-movie-603\",\"mediaType\":\"movie\",\"source\":\"justwatch\","
                + "\"sourceId\":\"603\",\"title\":\"Matrix\",\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"not_on_plex\",\"libraryMembership\":\"not_on_watchlist\","
                + "\"addedAt\":\"\",\"updatedAt\":\"\",\"tmdbId\":603,\"genres\":[\"Action\"],"
                + "\"runtimeMinutes\":136,\"watched\":false,"
                + "\"ratings\":{\"imdb\":8.7,\"rottenTomatoes\":83,\"metacritic\":null,\"letterboxd\":null},"
                + "\"streamingLinks\":[{\"providerId\":119,\"providerName\":\"Amazon Prime Video\","
                + "\"webUrl\":\"https://app.primevideo.com/1\",\"androidUrl\":null,\"androidTvUrl\":null}]}]";

        WatchlistItem item = WatchlistApiClient.parseItems(json).get(0);

        assertTrue(item.isOutsideLibrary());
        assertEquals(Integer.valueOf(603), item.facts().tmdbId);
        assertEquals(Integer.valueOf(136), item.facts().runtimeMinutes);
        assertEquals(Integer.valueOf(83), item.facts().rottenTomatoes);
        assertNull(item.facts().metacritic);
        assertEquals("Amazon Prime Video", item.facts().links.get(0).providerName());
        assertEquals(1, WatchlistItemDetails.fromItem(item).streamingLinks().size());
    }

    @Test
    public void parseDownloadStatus_readsProgressAndUnknownTime() throws Exception {
        DownloadStatus running = WatchlistApiClient.parseDownloadStatus(
                "{\"status\":\"downloading\",\"progress\":42,\"minutesLeft\":35,\"stalled\":false}");
        assertEquals(42, running.progress);
        assertEquals(Integer.valueOf(35), running.minutesLeft);
        assertTrue(running.isActive());

        DownloadStatus none = WatchlistApiClient.parseDownloadStatus(
                "{\"status\":\"none\",\"progress\":null,\"minutesLeft\":null,\"stalled\":false}");
        assertFalse(none.isRequested());
    }

    @Test
    public void buildSearchPath_escapesQuery() throws Exception {
        assertEquals(
                "/api/search?scope=everywhere&query=ojciec+%26+c%C3%B3rka",
                WatchlistApiClient.buildSearchPath("ojciec & c\u00f3rka", true));
    }

    @Test
    public void parseStreamingServices_readsChoice() throws Exception {
        StreamingService service = WatchlistApiClient.parseStreamingServices(
                "[{\"providerId\":8,\"name\":\"Netflix\",\"selected\":true}]").get(0);

        assertEquals(8, service.providerId);
        assertEquals("Netflix", service.name);
        assertTrue(service.selected);
    }

    @Test
    public void parseItems_parsesLibraryMembership() throws Exception {
        String json = "[{"
                + "\"id\":\"plex-movie-8132\","
                + "\"mediaType\":\"movie\","
                + "\"source\":\"plex\","
                + "\"sourceId\":\"8132\","
                + "\"title\":\"Dr. No\","
                + "\"year\":1962,"
                + "\"overview\":null,"
                + "\"posterUrl\":null,"
                + "\"backdropUrl\":null,"
                + "\"releaseStatus\":\"unknown\","
                + "\"availabilityStatus\":\"available_on_plex\","
                + "\"libraryMembership\":\"plex_only\","
                + "\"vodReleaseKnown\":false,"
                + "\"releasedOnVod\":false,"
                + "\"vodRegions\":[],"
                + "\"ownedServiceAvailability\":[\"plex\"],"
                + "\"addedAt\":\"2026-06-06T10:00:00Z\","
                + "\"updatedAt\":\"2026-06-06T10:00:00Z\""
                + "}]";

        WatchlistItem item = WatchlistApiClient.parseItems(json).get(0);

        assertEquals("plex_only", item.libraryMembership());
    }

    @Test
    public void parseItems_whenVodFieldsMissing_defaultsToNotReleasedOnVod() throws Exception {
        String json = "[{"
                + "\"id\":\"movie-future\","
                + "\"mediaType\":\"movie\","
                + "\"source\":\"letterboxd\","
                + "\"sourceId\":\"letterboxd-future\","
                + "\"title\":\"Future Movie\","
                + "\"year\":2026,"
                + "\"overview\":null,"
                + "\"posterUrl\":null,"
                + "\"backdropUrl\":null,"
                + "\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"not_on_plex\","
                + "\"addedAt\":\"2026-05-24T10:00:00+02:00\","
                + "\"updatedAt\":\"2026-05-25T10:00:00+02:00\""
                + "}]";

        WatchlistItem item = WatchlistApiClient.parseItems(json).get(0);

        assertEquals(false, item.vodReleaseKnown());
        assertEquals(false, item.releasedOnVod());
        assertEquals(0, item.vodRegions().size());
        assertEquals(0, item.ownedServiceAvailability().size());
    }

    @Test
    public void parseItems_parsesAddedAtAndUpdatedAt() throws Exception {
        String json = "[{"
                + "\"id\":\"tv-severance\","
                + "\"mediaType\":\"tv\","
                + "\"source\":\"tmdb\","
                + "\"sourceId\":\"tmdb-95396\","
                + "\"title\":\"Severance\","
                + "\"year\":2022,"
                + "\"overview\":\"Overview\","
                + "\"posterUrl\":null,"
                + "\"backdropUrl\":null,"
                + "\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"not_on_plex\","
                + "\"addedAt\":\"2026-05-23T09:30:00+02:00\","
                + "\"updatedAt\":\"2026-05-25T10:00:00+02:00\""
                + "}]";

        WatchlistItem item = WatchlistApiClient.parseItems(json).get(0);

        assertEquals("2026-05-23T09:30:00+02:00", item.addedAt());
        assertEquals("2026-05-25T10:00:00+02:00", item.updatedAt());
    }

    @Test
    public void resolveImageUrl_whenBackendReturnsRelativePath_usesBackendBaseUrl() {
        String imageUrl = WatchlistApiClient.resolveImageUrl(
                "http://10.0.2.2:5000/",
                "/api/images/tmdb/w500/poster.jpg");

        assertEquals("http://10.0.2.2:5000/api/images/tmdb/w500/poster.jpg", imageUrl);
    }

    @Test
    public void resolveImageUrl_whenBackendReturnsAbsolutePath_keepsOriginalUrl() {
        String imageUrl = WatchlistApiClient.resolveImageUrl(
                "http://10.0.2.2:5000",
                "https://image.example/poster.jpg");

        assertEquals("https://image.example/poster.jpg", imageUrl);
    }

    @Test
    public void parseSyncStatus_parsesSeededStatus() throws Exception {
        String json = "{"
                + "\"status\":\"seeded\","
                + "\"lastSuccessfulSyncAt\":\"2026-05-25T10:00:00+02:00\""
                + "}";

        SyncStatus status = WatchlistApiClient.parseSyncStatus(json);

        assertEquals("seeded", status.status());
        assertEquals("2026-05-25T10:00:00+02:00", status.lastSuccessfulSyncAt());
    }

    @Test
    public void buildAvailabilityRefreshPath_usesStartupRefreshEndpoint() {
        assertEquals("/api/sync/availability/refresh", WatchlistApiClient.buildAvailabilityRefreshPath());
    }

    @Test
    public void parseAvailabilityRefreshResult_parsesCompletedResponse() throws Exception {
        String json = "{"
                + "\"status\":\"completed\","
                + "\"ranPlexSync\":true,"
                + "\"reason\":\"stale\","
                + "\"startedAt\":\"2026-06-05T12:00:00Z\","
                + "\"finishedAt\":\"2026-06-05T12:00:05Z\","
                + "\"plex\":{\"watchlistItemsMatched\":40}"
                + "}";

        AvailabilityRefreshResult result = WatchlistApiClient.parseAvailabilityRefreshResult(json);

        assertEquals("completed", result.status());
        assertEquals(true, result.ranPlexSync());
        assertEquals("stale", result.reason());
    }

    @Test
    public void parseAvailabilityRefreshResult_parsesSkippedResponse() throws Exception {
        String json = "{"
                + "\"status\":\"skipped\","
                + "\"ranPlexSync\":false,"
                + "\"reason\":\"fresh\","
                + "\"startedAt\":\"2026-06-05T12:00:00Z\","
                + "\"finishedAt\":\"2026-06-05T12:00:00Z\","
                + "\"plex\":null"
                + "}";

        AvailabilityRefreshResult result = WatchlistApiClient.parseAvailabilityRefreshResult(json);

        assertEquals("skipped", result.status());
        assertEquals(false, result.ranPlexSync());
        assertEquals("fresh", result.reason());
    }

    @Test
    public void buildWatchlistDetailPath_usesItemId() {
        assertEquals("/api/watchlist/movie-dune-part-two", WatchlistApiClient.buildWatchlistDetailPath("movie-dune-part-two"));
    }

    @Test
    public void parseItemDetails_parsesRichDetailJson() throws Exception {
        String json = "{"
                + "\"id\":\"movie-dune-part-two\","
                + "\"mediaType\":\"movie\","
                + "\"source\":\"letterboxd\","
                + "\"sourceId\":\"letterboxd-dune-part-two\","
                + "\"title\":\"Dune: Part Two\","
                + "\"year\":2024,"
                + "\"overview\":\"Overview\","
                + "\"posterUrl\":\"/api/images/tmdb/w500/poster.jpg\","
                + "\"backdropUrl\":\"/api/images/tmdb/w1280/backdrop.jpg\","
                + "\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"available_on_plex\","
                + "\"libraryMembership\":\"watchlist_and_plex\","
                + "\"vodReleaseKnown\":true,"
                + "\"releasedOnVod\":true,"
                + "\"vodRegions\":[\"PL\"],"
                + "\"ownedServiceAvailability\":[\"Amazon Prime Video\"],"
                + "\"addedAt\":\"2026-05-24T10:00:00+02:00\","
                + "\"updatedAt\":\"2026-05-25T10:00:00+02:00\","
                + "\"genres\":[\"Science Fiction\",\"Adventure\"],"
                + "\"runtimeMinutes\":166,"
                + "\"originalLanguage\":\"en\","
                + "\"tmdbVoteAverage\":8.1,"
                + "\"tmdbVoteCount\":7000,"
                + "\"primaryActionLabel\":\"Open in Plex\","
                + "\"primaryActionEnabled\":true,"
                + "\"primaryActionTarget\":null,"
                + "\"streamingLinks\":[{\"providerId\":1899,\"providerName\":\"HBO Max\","
                + "\"webUrl\":\"https://play.hbomax.com/show/1\","
                + "\"androidUrl\":\"https://play.hbomax.com/video/watch/1\",\"androidTvUrl\":null}]"
                + "}";

        WatchlistItemDetails details = WatchlistApiClient.parseItemDetails(json, "http://10.0.2.2:5000");

        assertEquals("movie-dune-part-two", details.id());
        assertEquals("http://10.0.2.2:5000/api/images/tmdb/w500/poster.jpg", details.posterUrl());
        assertEquals(Integer.valueOf(166), details.runtimeMinutes());
        assertEquals("en", details.originalLanguage());
        assertEquals(Double.valueOf(8.1), details.tmdbVoteAverage());
        assertEquals(Integer.valueOf(7000), details.tmdbVoteCount());
        assertEquals("Science Fiction", details.genres().get(0));
        assertEquals("Open in Plex", details.primaryActionLabel());
        assertEquals(true, details.primaryActionEnabled());
        assertEquals(null, details.primaryActionTarget());
        assertEquals("watchlist_and_plex", details.libraryMembership());
        assertEquals(1, details.streamingLinks().size());
        assertEquals("HBO Max", details.streamingLinks().get(0).providerName());
        assertEquals("https://play.hbomax.com/video/watch/1", details.streamingLinks().get(0).androidUrl());
        assertEquals(null, details.streamingLinks().get(0).androidTvUrl());
    }

    @Test
    public void parseItemDetails_readsPlexLink() throws Exception {
        String url = "plex://libraries/server-1/unmatched/%2Flibrary%2Fmetadata%2F42";
        String json = "{\"id\":\"plex-movie-42\",\"mediaType\":\"movie\",\"source\":\"plex\",\"sourceId\":\"42\","
                + "\"title\":\"Alien\",\"releaseStatus\":\"unknown\",\"availabilityStatus\":\"available_on_plex\","
                + "\"addedAt\":\"\",\"updatedAt\":\"\",\"plexUrl\":\"" + url + "\"}";

        WatchlistItemDetails details = WatchlistApiClient.parseItemDetails(json);

        assertEquals(url, details.plexUrl());
        assertEquals(true, details.isInLibrary());
    }

    @Test
    public void parseItemDetails_whenOptionalFieldsMissing_defaultsSafely() throws Exception {
        String json = "{"
                + "\"id\":\"movie-minimal\","
                + "\"mediaType\":\"movie\","
                + "\"source\":\"letterboxd\","
                + "\"sourceId\":\"source\","
                + "\"title\":\"Minimal\","
                + "\"year\":null,"
                + "\"overview\":null,"
                + "\"posterUrl\":null,"
                + "\"backdropUrl\":null,"
                + "\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"not_on_plex\","
                + "\"vodReleaseKnown\":false,"
                + "\"releasedOnVod\":false,"
                + "\"vodRegions\":[],"
                + "\"ownedServiceAvailability\":[],"
                + "\"addedAt\":\"2026-05-24T10:00:00+02:00\","
                + "\"updatedAt\":\"2026-05-25T10:00:00+02:00\","
                + "\"primaryActionLabel\":\"Unavailable\","
                + "\"primaryActionEnabled\":false,"
                + "\"primaryActionTarget\":null"
                + "}";

        WatchlistItemDetails details = WatchlistApiClient.parseItemDetails(json);

        assertEquals(0, details.genres().size());
        assertEquals(null, details.runtimeMinutes());
        assertEquals(null, details.originalLanguage());
        assertEquals(null, details.tmdbVoteAverage());
        assertEquals(null, details.tmdbVoteCount());
        assertEquals(0, details.streamingLinks().size());
    }


    @Test
    public void parsePopular_readsRankingsAndOffers() throws Exception {
        String item = "\"source\":\"justwatch\",\"sourceId\":\"1\",\"releaseStatus\":\"released\","
                + "\"availabilityStatus\":\"not_on_plex\",\"libraryMembership\":\"not_on_watchlist\","
                + "\"addedAt\":\"\",\"updatedAt\":\"\",\"tmdbId\":1";
        String json = "{\"movies\":[{\"id\":\"vod-movie-1\",\"mediaType\":\"movie\",\"title\":\"Odyseja\"," + item
                + ",\"offers\":{\"subscription\":[],\"free\":[],\"rentOrBuy\":[\"Rakuten TV\"]}}],"
                + "\"series\":[{\"id\":\"vod-tv-1\",\"mediaType\":\"tv\",\"title\":\"Cisza\"," + item + "}],"
                + "\"worldMovies\":[],\"worldSeries\":[]}";

        Popular popular = Popular.parse(json, "http://home");

        assertEquals(List.of("Rakuten TV"), popular.movies.get(0).facts().offers.rentOrBuy);
        assertEquals(true, Catalog.isSeries(popular.series.get(0)));
        assertEquals(true, popular.series.get(0).isOutsideLibrary());
        assertEquals(List.of(), popular.series.get(0).facts().offers.subscription);
        assertEquals(2, popular.all().size());
    }
}
