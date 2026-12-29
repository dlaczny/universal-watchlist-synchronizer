package com.watchlist.tv;

import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** A title that was watched in a streaming app, and what the backend made of it. */
final class VodPlay {
    static final String CERTAIN = "certain";
    static final String UNCERTAIN = "uncertain";
    static final String UNFINISHED = "unfinished";

    final String app;
    /** What the app said. */
    final String reported;
    final String watchedAt;
    final String status;
    /** Titles that fit, for example "Fallout S2E8 Strip". */
    final List<String> matches;

    private VodPlay(String app, String reported, String watchedAt, String status, List<String> matches) {
        this.app = app;
        this.reported = reported;
        this.watchedAt = watchedAt;
        this.status = status;
        this.matches = matches;
    }

    String serviceName() {
        switch (app) {
            case "com.wbd.stream":
                return "HBO Max";
            case "com.skyshowtime.skyshowtime.google":
                return "SkyShowtime";
            case "com.disney.disneyplus":
                return "Disney+";
            case "com.crunchyroll.crunchyroid":
                return "Crunchyroll";
            default:
                return "Prime Video";
        }
    }

    static List<VodPlay> parse(String json) throws JSONException {
        JSONArray array = new JSONArray(json);
        List<VodPlay> plays = new ArrayList<>();
        for (int index = 0; index < array.length(); index++) {
            JSONObject play = array.getJSONObject(index);
            List<String> matches = new ArrayList<>();
            JSONArray found = play.getJSONArray("matches");
            for (int match = 0; match < found.length(); match++) {
                matches.add(describe(found.getJSONObject(match)));
            }
            plays.add(new VodPlay(
                    play.getString("app"),
                    play.getString("reported"),
                    play.getString("watchedAt"),
                    play.getString("status"),
                    matches));
        }
        return plays;
    }

    private static String describe(JSONObject match) throws JSONException {
        String title = match.getString("title");
        if (!match.getBoolean("isSeries")) {
            return title;
        }
        String episode = match.isNull("episodeTitle") ? "" : " " + match.getString("episodeTitle");
        return title + " S" + match.getInt("seasonNumber") + "E" + match.getInt("episodeNumber") + episode;
    }
}
