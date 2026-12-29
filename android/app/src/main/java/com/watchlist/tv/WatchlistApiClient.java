package com.watchlist.tv;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

public final class WatchlistApiClient {
    static final String WATCHLIST_PATH = "/api/watchlist?collection=all"
            + "&availability=plex,not_on_plex,unreleased,unknown_match&sort=added_desc";

    private static final String STREAMING_SERVICES_PATH = "/api/settings/streaming-services";

    private final String baseUrl;

    public WatchlistApiClient(String baseUrl) {
        this.baseUrl = trimTrailingSlash(baseUrl);
    }

    /** Every title, newest first. The screens filter and sort locally. */
    public List<WatchlistItem> getWatchlist() throws IOException, JSONException {
        return parseItems(get(WATCHLIST_PATH), baseUrl);
    }

    public WatchlistItemDetails getWatchlistItemDetails(String id) throws IOException, JSONException {
        String json = get(buildWatchlistDetailPath(id));
        return parseItemDetails(json, baseUrl);
    }

    /** Titles on the chosen streaming services, or any title when searching everywhere. */
    public List<WatchlistItem> search(String query, boolean everywhere) throws IOException, JSONException {
        return parseItems(get(buildSearchPath(query, everywhere)), baseUrl);
    }

    static String buildSearchPath(String query, boolean everywhere) throws IOException {
        return "/api/search?scope=" + (everywhere ? "everywhere" : "streaming")
                + "&query=" + URLEncoder.encode(query, "UTF-8");
    }

    public List<StreamingService> getStreamingServices() throws IOException, JSONException {
        return parseStreamingServices(get(STREAMING_SERVICES_PATH));
    }

    public List<StreamingService> saveStreamingServices(List<StreamingService> services)
            throws IOException, JSONException {
        JSONArray selected = new JSONArray();
        for (StreamingService service : services) {
            if (service.selected) {
                selected.put(service.providerId);
            }
        }
        Response response = send("PUT", STREAMING_SERVICES_PATH, new JSONObject().put("providerIds", selected).toString());
        return parseStreamingServices(response.requireSuccess());
    }

    Popular getPopular() throws IOException, JSONException {
        return Popular.parse(get("/api/popular"), baseUrl);
    }

    /** Reports a title that was watched in a streaming app. */
    void sendVodPlay(JSONObject play) throws IOException {
        Response response = send("POST", "/api/vod/plays", play.toString());
        // The backend refuses a play that makes no sense, and would refuse it again.
        if (response.statusCode != HttpURLConnection.HTTP_BAD_REQUEST) {
            response.requireSuccess();
        }
    }

    /** Titles that were watched in streaming apps, the newest first. */
    List<VodPlay> getVodPlays() throws IOException, JSONException {
        return VodPlay.parse(get("/api/vod/plays"));
    }

    /** Films and episodes that were stopped in the middle in Plex, the last one first. */
    List<StartedTitle> getStarted() throws IOException, JSONException {
        return StartedTitle.parse(get("/api/plex/started"));
    }

    Cleanup getCleanup() throws IOException, JSONException {
        return Cleanup.parse(get("/api/cleanup"), baseUrl);
    }

    /** Protects a movie or a whole series from the automatic deletion, or takes that back. */
    void setKept(WatchlistItem item, boolean kept) throws IOException, JSONException {
        JSONObject request = new JSONObject()
                .put("mediaType", item.series() == null ? "movie" : "tv")
                .put("tmdbId", Cleanup.tmdbId(item))
                .put("kept", kept);
        send("PUT", "/api/cleanup/kept", request.toString()).requireSuccess();
    }

    /**
     * Puts a movie, or files of a series, on the shelf of titles to delete. Without a season it is the
     * whole series, and without an episode the whole season. Returns the status.
     */
    String requestRemoval(boolean series, int tmdbId, Integer season, Integer episode)
            throws IOException, JSONException {
        JSONObject request = new JSONObject()
                .put("mediaType", series ? "tv" : "movie")
                .put("tmdbId", tmdbId)
                .put("seasonNumber", season)
                .put("episodeNumber", episode);
        return new JSONObject(send("POST", "/api/cleanup/requests", request.toString()).requireSuccess())
                .getString("status");
    }

    static List<StreamingService> parseStreamingServices(String json) throws JSONException {
        JSONArray array = new JSONArray(json);
        List<StreamingService> services = new ArrayList<>();
        for (int index = 0; index < array.length(); index++) {
            JSONObject service = array.getJSONObject(index);
            services.add(new StreamingService(
                    service.getInt("providerId"),
                    service.getString("name"),
                    service.getBoolean("selected")));
        }
        return services;
    }

    /** Asks the backend to download a movie. Returns its status, also when the request was refused. */
    public String requestMovie(int tmdbId) throws IOException, JSONException {
        Response response = send("POST", "/api/requests/movies", new JSONObject().put("tmdbId", tmdbId).toString());
        return new JSONObject(response.body).optString("status", "unavailable");
    }

    /** What Sonarr has of the series, or why it cannot be read. */
    SeasonDownloads getSeasonDownloads(int tmdbId) throws IOException, JSONException {
        return SeasonDownloads.parse(send("GET", "/api/requests/series/" + tmdbId, null).body);
    }

    /** Reads how far a requested season is. */
    DownloadStatus getSeasonStatus(int tmdbId, int seasonNumber) throws IOException, JSONException {
        return parseDownloadStatus(get("/api/requests/series/" + tmdbId + "/seasons/" + seasonNumber));
    }

    /** Asks the backend to download a season. Returns its status, also when the request was refused. */
    String requestSeason(int tmdbId, int seasonNumber) throws IOException, JSONException {
        JSONObject request = new JSONObject().put("tmdbId", tmdbId).put("seasonNumber", seasonNumber);
        Response response = send("POST", "/api/requests/series", request.toString());
        return new JSONObject(response.body).optString("status", "unavailable");
    }

    /** Marks episodes as watched in Trakt, or takes back what was marked here. */
    WatchedChange changeWatched(int tmdbId, List<SeriesInfo.Episode> episodes, boolean undo)
            throws IOException, JSONException {
        String path = "/api/watched/episodes" + (undo ? "/undo" : "");
        return WatchedChange.parse(send("POST", path, WatchedChange.request(tmdbId, episodes).toString()).body);
    }

    /** Reads how far a requested movie is. */
    DownloadStatus getMovieStatus(int tmdbId) throws IOException, JSONException {
        return parseDownloadStatus(get("/api/requests/movies/" + tmdbId));
    }

    static DownloadStatus parseDownloadStatus(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new DownloadStatus(
                object.getString("status"),
                object.optInt("progress"),
                nullableInt(object, "minutesLeft"),
                object.optBoolean("stalled"));
    }

    public static String buildAvailabilityRefreshPath() {
        return "/api/sync/availability/refresh";
    }

    public static String buildWatchlistDetailPath(String id) {
        return "/api/watchlist/" + id;
    }

    public SyncStatus getSyncStatus() throws IOException, JSONException {
        return parseSyncStatus(get("/api/sync/status"));
    }

    public AvailabilityRefreshResult refreshAvailability() throws IOException, JSONException {
        return parseAvailabilityRefreshResult(post(buildAvailabilityRefreshPath()));
    }

    public static List<WatchlistItem> parseItems(String json) throws JSONException {
        return parseItems(json, null);
    }

    static List<WatchlistItem> parseItems(String json, String baseUrl) throws JSONException {
        JSONArray array = new JSONArray(json);
        List<WatchlistItem> items = new ArrayList<>();

        for (int index = 0; index < array.length(); index++) {
            JSONObject item = array.getJSONObject(index);
            items.add(new WatchlistItem(
                    item.getString("id"),
                    item.getString("mediaType"),
                    item.getString("source"),
                    item.getString("sourceId"),
                    item.getString("title"),
                    item.has("year") && !item.isNull("year") ? item.getInt("year") : null,
                    nullableString(item, "overview"),
                    resolveImageUrl(baseUrl, nullableString(item, "posterUrl")),
                    resolveImageUrl(baseUrl, nullableString(item, "backdropUrl")),
                    item.getString("releaseStatus"),
                    item.getString("availabilityStatus"),
                    item.optString("libraryMembership", WatchlistItem.MEMBERSHIP_WATCHLIST),
                    item.has("vodReleaseKnown") && !item.isNull("vodReleaseKnown")
                            && item.getBoolean("vodReleaseKnown"),
                    item.has("releasedOnVod") && !item.isNull("releasedOnVod")
                            && item.getBoolean("releasedOnVod"),
                    parseStringArray(item.optJSONArray("vodRegions")),
                    parseStringArray(item.optJSONArray("ownedServiceAvailability")),
                    item.getString("addedAt"),
                    item.getString("updatedAt"),
                    parseFacts(item),
                    SeriesInfo.parse(item)));
        }

        return items;
    }

    private static TitleFacts parseFacts(JSONObject item) throws JSONException {
        JSONObject ratings = item.optJSONObject("ratings");
        if (ratings == null) {
            ratings = new JSONObject();
        }
        JSONObject saga = item.optJSONObject("saga");
        return new TitleFacts(
                nullableInt(item, "tmdbId"),
                parseStringArray(item.optJSONArray("genres")),
                nullableInt(item, "runtimeMinutes"),
                nullableString(item, "originalLanguage"),
                item.has("watched") && !item.isNull("watched") ? item.getBoolean("watched") : null,
                nullableDouble(ratings, "imdb"),
                nullableInt(ratings, "rottenTomatoes"),
                nullableInt(ratings, "metacritic"),
                nullableDouble(ratings, "letterboxd"),
                parseStreamingLinks(item.optJSONArray("streamingLinks")),
                parseStringArray(item.optJSONArray("moods")),
                saga == null ? null : nullableInt(saga, "id"),
                saga == null ? null : nullableString(saga, "name"),
                saga == null ? null : nullableString(saga, "releaseDate"),
                item.isNull("libraryAddedAt") ? "" : item.getString("libraryAddedAt"),
                parseOffers(item.optJSONObject("offers")));
    }

    private static MarketOffers parseOffers(JSONObject offers) throws JSONException {
        return offers == null
                ? MarketOffers.NONE
                : new MarketOffers(
                        parseStringArray(offers.optJSONArray("subscription")),
                        parseStringArray(offers.optJSONArray("free")),
                        parseStringArray(offers.optJSONArray("rentOrBuy")));
    }

    private static Integer nullableInt(JSONObject object, String name) throws JSONException {
        return object.has(name) && !object.isNull(name) ? object.getInt(name) : null;
    }

    private static Double nullableDouble(JSONObject object, String name) throws JSONException {
        return object.has(name) && !object.isNull(name) ? object.getDouble(name) : null;
    }

    public static WatchlistItemDetails parseItemDetails(String json) throws JSONException {
        return parseItemDetails(json, null);
    }

    public static WatchlistItemDetails parseItemDetails(String json, String baseUrl) throws JSONException {
        JSONObject item = new JSONObject(json);
        return new WatchlistItemDetails(
                item.getString("id"),
                item.getString("mediaType"),
                item.getString("source"),
                item.getString("sourceId"),
                item.getString("title"),
                item.has("year") && !item.isNull("year") ? item.getInt("year") : null,
                nullableString(item, "overview"),
                resolveImageUrl(baseUrl, nullableString(item, "posterUrl")),
                resolveImageUrl(baseUrl, nullableString(item, "backdropUrl")),
                item.getString("releaseStatus"),
                item.getString("availabilityStatus"),
                item.optString("libraryMembership", WatchlistItem.MEMBERSHIP_WATCHLIST),
                item.has("vodReleaseKnown") && !item.isNull("vodReleaseKnown")
                        && item.getBoolean("vodReleaseKnown"),
                item.has("releasedOnVod") && !item.isNull("releasedOnVod")
                        && item.getBoolean("releasedOnVod"),
                parseStringArray(item.optJSONArray("vodRegions")),
                parseStringArray(item.optJSONArray("ownedServiceAvailability")),
                item.getString("addedAt"),
                item.getString("updatedAt"),
                parseStringArray(item.optJSONArray("genres")),
                item.has("runtimeMinutes") && !item.isNull("runtimeMinutes") ? item.getInt("runtimeMinutes") : null,
                nullableString(item, "originalLanguage"),
                item.has("tmdbVoteAverage") && !item.isNull("tmdbVoteAverage") ? item.getDouble("tmdbVoteAverage") : null,
                item.has("tmdbVoteCount") && !item.isNull("tmdbVoteCount") ? item.getInt("tmdbVoteCount") : null,
                item.optString("primaryActionLabel", "Unavailable"),
                item.has("primaryActionEnabled") && !item.isNull("primaryActionEnabled")
                        && item.getBoolean("primaryActionEnabled"),
                nullableString(item, "primaryActionTarget"),
                parseStreamingLinks(item.optJSONArray("streamingLinks")),
                nullableString(item, "plexUrl"),
                nullableString(item, "plezyUrl"),
                SeriesInfo.parse(item));
    }

    private static List<StreamingLink> parseStreamingLinks(JSONArray array) throws JSONException {
        List<StreamingLink> links = new ArrayList<>();
        if (array == null) {
            return links;
        }

        for (int index = 0; index < array.length(); index++) {
            JSONObject link = array.getJSONObject(index);
            links.add(new StreamingLink(
                    link.getString("providerName"),
                    link.getString("webUrl"),
                    nullableString(link, "androidUrl"),
                    nullableString(link, "androidTvUrl")));
        }

        return links;
    }

    private static List<String> parseStringArray(JSONArray array) throws JSONException {
        List<String> values = new ArrayList<>();
        if (array == null) {
            return values;
        }

        for (int index = 0; index < array.length(); index++) {
            values.add(array.getString(index));
        }

        return values;
    }

    static String resolveImageUrl(String baseUrl, String imageUrl) {
        if (imageUrl == null || imageUrl.isEmpty() || !imageUrl.startsWith("/")) {
            return imageUrl;
        }

        if (baseUrl == null || baseUrl.isEmpty()) {
            return imageUrl;
        }

        return trimTrailingSlash(baseUrl) + imageUrl;
    }

    public static SyncStatus parseSyncStatus(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new SyncStatus(
                object.getString("status"),
                object.getString("lastSuccessfulSyncAt"));
    }

    public static AvailabilityRefreshResult parseAvailabilityRefreshResult(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new AvailabilityRefreshResult(
                object.getString("status"),
                object.getBoolean("ranPlexSync"),
                object.getString("reason"));
    }

    private static String nullableString(JSONObject object, String name) throws JSONException {
        return object.has(name) && !object.isNull(name) ? object.getString(name) : null;
    }

    private String get(String path) throws IOException {
        return send("GET", path, null).requireSuccess();
    }

    private String post(String path) throws IOException {
        return send("POST", path, "").requireSuccess();
    }

    private Response send(String method, String path, String body) throws IOException {
        HttpURLConnection connection = (HttpURLConnection) new URL(baseUrl + path).openConnection();
        connection.setConnectTimeout(5000);
        // Changes can wait for Plex or Radarr.
        connection.setReadTimeout(body == null ? 15000 : 70000);
        connection.setRequestMethod(method);
        if (body != null) {
            byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
            connection.setDoOutput(true);
            connection.setFixedLengthStreamingMode(bytes.length);
            if (bytes.length > 0) {
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
            }
            try (OutputStream output = connection.getOutputStream()) {
                output.write(bytes);
            }
        }

        int statusCode = connection.getResponseCode();
        InputStream stream = statusCode >= 200 && statusCode < 300
                ? connection.getInputStream()
                : connection.getErrorStream();
        String content = readAll(stream);
        connection.disconnect();
        return new Response(statusCode, content);
    }

    private static final class Response {
        final int statusCode;
        final String body;

        Response(int statusCode, String body) {
            this.statusCode = statusCode;
            this.body = body;
        }

        String requireSuccess() throws IOException {
            if (statusCode < 200 || statusCode >= 300) {
                throw new IOException("Backend returned HTTP " + statusCode + ": " + body);
            }
            return body;
        }
    }

    private static String readAll(InputStream stream) throws IOException {
        if (stream == null) {
            return "";
        }

        StringBuilder builder = new StringBuilder();
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(stream, StandardCharsets.UTF_8))) {
            String line;
            while ((line = reader.readLine()) != null) {
                builder.append(line);
            }
        }

        return builder.toString();
    }

    private static String trimTrailingSlash(String value) {
        if (value.endsWith("/")) {
            return value.substring(0, value.length() - 1);
        }

        return value;
    }
}
