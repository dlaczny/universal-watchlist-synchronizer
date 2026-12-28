package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** Progress through a series. The list of titles leaves the seasons out. */
public final class SeriesInfo implements Serializable {
    private static final long serialVersionUID = 1L;

    final int tmdbId;
    final int airedEpisodes;
    final int watchedEpisodes;
    /** Episode to watch now, or null when there is none. */
    final Episode next;
    /** ISO time of the newest watched episode, or an empty text. */
    final String lastWatchedAt;
    final List<Season> seasons;

    SeriesInfo(
            int tmdbId, int airedEpisodes, int watchedEpisodes, Episode next, String lastWatchedAt, List<Season> seasons) {
        this.tmdbId = tmdbId;
        this.airedEpisodes = airedEpisodes;
        this.watchedEpisodes = watchedEpisodes;
        this.next = next;
        this.lastWatchedAt = lastWatchedAt;
        this.seasons = seasons;
    }

    boolean isStarted() {
        return watchedEpisodes > 0;
    }

    /** Season with the episode to watch now, or the newest one that has aired. */
    Season currentSeason() {
        Season current = null;
        for (Season season : seasons) {
            if (next != null && season.number == next.season) {
                return season;
            }
            if (current == null || season.airedEpisodes > 0) {
                current = season;
            }
        }
        return current;
    }

    /** Reads the "tv" object of a title, or returns null for a film. */
    static SeriesInfo parse(JSONObject title) throws JSONException {
        JSONObject tv = title.optJSONObject("tv");
        if (tv == null) {
            return null;
        }
        List<Season> seasons = new ArrayList<>();
        JSONArray array = tv.optJSONArray("seasons");
        for (int index = 0; array != null && index < array.length(); index++) {
            Season season = Season.parse(array.getJSONObject(index));
            if (season.number > 0 && !season.episodes.isEmpty()) {
                seasons.add(season);
            }
        }
        JSONObject next = tv.optJSONObject("nextEpisode");
        return new SeriesInfo(
                tv.getInt("tmdbId"),
                tv.optInt("airedEpisodes"),
                tv.optInt("completedEpisodes"),
                next == null ? null : Episode.parse(next),
                text(tv, "lastWatchedAt"),
                seasons);
    }

    private static String text(JSONObject object, String name) throws JSONException {
        return object.has(name) && !object.isNull(name) ? object.getString(name) : "";
    }

    static final class Season implements Serializable {
        private static final long serialVersionUID = 1L;

        final int number;
        final int airedEpisodes;
        final int watchedEpisodes;
        final List<Episode> episodes;

        Season(int number, int airedEpisodes, int watchedEpisodes, List<Episode> episodes) {
            this.number = number;
            this.airedEpisodes = airedEpisodes;
            this.watchedEpisodes = watchedEpisodes;
            this.episodes = episodes;
        }

        private static Season parse(JSONObject season) throws JSONException {
            List<Episode> episodes = new ArrayList<>();
            JSONArray array = season.optJSONArray("episodes");
            for (int index = 0; array != null && index < array.length(); index++) {
                episodes.add(Episode.parse(array.getJSONObject(index)));
            }
            return new Season(
                    season.getInt("seasonNumber"),
                    season.optInt("airedEpisodes"),
                    season.optInt("completedEpisodes"),
                    episodes);
        }
    }

    static final class Episode implements Serializable {
        private static final long serialVersionUID = 1L;

        final int season;
        final int number;
        final String title;
        /** ISO date, or an empty text when it is not known. */
        final String airDate;
        final boolean watched;

        Episode(int season, int number, String title, String airDate, boolean watched) {
            this.season = season;
            this.number = number;
            this.title = title;
            this.airDate = airDate;
            this.watched = watched;
        }

        /** Short name such as S3E4. */
        String code() {
            return "S" + season + "E" + number;
        }

        String label() {
            return title.isEmpty() ? code() : code() + "  \u2022  " + title;
        }

        private static Episode parse(JSONObject episode) throws JSONException {
            String airedAt = text(episode, "airedAt");
            return new Episode(
                    episode.getInt("seasonNumber"),
                    episode.getInt("episodeNumber"),
                    text(episode, "title"),
                    airedAt.length() < 10 ? "" : airedAt.substring(0, 10),
                    episode.optBoolean("watched"));
        }
    }
}
