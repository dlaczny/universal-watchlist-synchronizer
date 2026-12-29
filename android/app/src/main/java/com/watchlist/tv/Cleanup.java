package com.watchlist.tv;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TimeZone;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** Titles whose files the server deletes soon, and titles that the user keeps. */
final class Cleanup {
    static final Cleanup NONE = new Cleanup();
    private static final long DAY_MS = 24L * 60 * 60 * 1000;
    private static final Pattern EPISODES = Pattern.compile(" S(\\d+)((?:E\\d+)+)$");

    /** One entry for each movie or series, the first to be deleted at the front. */
    final List<WatchlistItem> items = new ArrayList<>();
    private final Set<String> kept = new HashSet<>();
    private final Map<String, String> removeAt = new HashMap<>();
    private final Map<String, List<Episode>> episodes = new HashMap<>();

    /** Whether the server deletes anything. Without that nothing can be put on the shelf. */
    boolean enabled;

    private Cleanup() {
    }

    static Cleanup parse(String json, String baseUrl) throws JSONException {
        JSONObject object = new JSONObject(json);
        Cleanup cleanup = new Cleanup();
        cleanup.enabled = object.optBoolean("enabled");
        JSONArray keys = object.getJSONArray("kept");
        for (int index = 0; index < keys.length(); index++) {
            cleanup.kept.add(keys.getString(index));
        }
        JSONArray scheduled = object.getJSONArray("scheduled");
        JSONArray items = new JSONArray();
        for (int index = 0; index < scheduled.length(); index++) {
            JSONObject title = scheduled.getJSONObject(index);
            String key = title.getString("keepKey");
            String time = title.getString("removeAt");
            String earlier = cleanup.removeAt.get(key);
            if (earlier == null && !title.isNull("item")) {
                items.put(title.getJSONObject("item"));
            }
            // Every time is in UTC and has the same format, so the text can be compared.
            if (earlier == null || time.compareTo(earlier) < 0) {
                cleanup.removeAt.put(key, time);
            }
            cleanup.addEpisodes(key, title.optString("title"), HomeRow.time(time));
        }
        cleanup.items.addAll(WatchlistApiClient.parseItems(items.toString(), baseUrl));
        return cleanup;
    }

    /** One file can have more than one episode: "Title S1E2E3". */
    private void addEpisodes(String key, String title, long time) {
        Matcher matcher = EPISODES.matcher(title);
        if (!key.startsWith("series:") || !matcher.find()) {
            return;
        }
        List<Episode> files = episodes.get(key);
        if (files == null) {
            files = new ArrayList<>();
            episodes.put(key, files);
        }
        for (String number : matcher.group(2).substring(1).split("E")) {
            files.add(new Episode(time, Integer.parseInt(matcher.group(1)), Integer.parseInt(number)));
        }
    }

    /** The episodes that go on each day, such as "S3E2–E8, S4E1", by the first time of the day. */
    Map<Long, String> episodesByDay(WatchlistItem item, TimeZone zone) {
        Map<Long, String> result = new TreeMap<>();
        List<Episode> files = episodes.get(key(item));
        if (files == null || removeAt(item) == 0) {
            return result;
        }
        Map<Long, Long> firstTimes = new TreeMap<>();
        Map<Long, TreeMap<Integer, TreeSet<Integer>>> days = new TreeMap<>();
        for (Episode file : files) {
            long day = Math.floorDiv(file.time + zone.getOffset(file.time), DAY_MS);
            Long first = firstTimes.get(day);
            firstTimes.put(day, first == null ? file.time : Math.min(first, file.time));
            if (!days.containsKey(day)) {
                days.put(day, new TreeMap<>());
            }
            TreeMap<Integer, TreeSet<Integer>> seasons = days.get(day);
            if (!seasons.containsKey(file.season)) {
                seasons.put(file.season, new TreeSet<>());
            }
            seasons.get(file.season).add(file.number);
        }
        for (Map.Entry<Long, TreeMap<Integer, TreeSet<Integer>>> day : days.entrySet()) {
            List<String> parts = new ArrayList<>();
            for (Map.Entry<Integer, TreeSet<Integer>> season : day.getValue().entrySet()) {
                parts.add("S" + season.getKey() + ranges(season.getValue()));
            }
            result.put(firstTimes.get(day.getKey()), String.join(", ", parts));
        }
        return result;
    }

    private static String ranges(TreeSet<Integer> numbers) {
        StringBuilder text = new StringBuilder();
        for (int number : numbers) {
            if (numbers.contains(number - 1)) {
                continue;
            }
            int last = number;
            while (numbers.contains(last + 1)) {
                last++;
            }
            text.append(text.length() == 0 ? "E" : ", E").append(number);
            if (last > number) {
                text.append("\u2013E").append(last);
            }
        }
        return text.toString();
    }

    /** What "Keep" marks: a movie or a whole series. Null when the title cannot be marked. */
    static String key(WatchlistItem item) {
        Integer tmdbId = tmdbId(item);
        return tmdbId == null ? null : (item.series() == null ? "movie:" : "series:") + tmdbId;
    }

    static Integer tmdbId(WatchlistItem item) {
        return item.series() == null ? item.facts().tmdbId : Integer.valueOf(item.series().tmdbId);
    }

    /** A kept series can still have single files on the shelf, and "Keep" takes them back. */
    boolean isKept(WatchlistItem item) {
        return kept.contains(key(item)) && !removeAt.containsKey(key(item));
    }

    /** When the title is deleted, in milliseconds, or zero when it is not going to be. */
    long removeAt(WatchlistItem item) {
        String time = removeAt.get(key(item));
        return time == null ? 0 : HomeRow.time(time);
    }

    void setKept(WatchlistItem item, boolean keep) {
        if (keep) {
            kept.add(key(item));
            removeAt.remove(key(item));
        } else {
            kept.remove(key(item));
        }
    }

    private static final class Episode {
        final long time;
        final int season;
        final int number;

        Episode(long time, int season, int number) {
            this.time = time;
            this.season = season;
            this.number = number;
        }
    }
}
