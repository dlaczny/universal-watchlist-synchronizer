package com.watchlist.tv;

import java.io.Serializable;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;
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
    /** Whether Trakt lists the series under "continue watching". */
    final boolean inProgress;
    final boolean onWatchlist;
    /** Newest episodes in Plex, or null when Plex has none. */
    final Added added;
    final List<Season> seasons;

    SeriesInfo(
            int tmdbId,
            int airedEpisodes,
            int watchedEpisodes,
            Episode next,
            String lastWatchedAt,
            boolean inProgress,
            boolean onWatchlist,
            Added added,
            List<Season> seasons) {
        this.tmdbId = tmdbId;
        this.airedEpisodes = airedEpisodes;
        this.watchedEpisodes = watchedEpisodes;
        this.next = next;
        this.lastWatchedAt = lastWatchedAt;
        this.inProgress = inProgress;
        this.onWatchlist = onWatchlist;
        this.added = added;
        this.seasons = seasons;
    }

    /** Finished and dropped series stay out of the lists; only the search finds them. */
    boolean isListed() {
        return inProgress || onWatchlist;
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

    /** Today as an ISO date. */
    static String today() {
        return new SimpleDateFormat("yyyy-MM-dd", Locale.US).format(new Date());
    }

    /** Aired episodes of the season that are not watched yet. */
    static List<Episode> unwatched(Season season, String today) {
        List<Episode> result = new ArrayList<>();
        for (Episode episode : season.episodes) {
            if (episode.canMark(today)) {
                result.add(episode);
            }
        }
        return result;
    }

    /**
     * Season worth downloading now, or zero: the one to start next, or the one after a season with
     * at most two episodes left.
     */
    int seasonToOffer(String today) {
        if (next == null || watchedEpisodes == 0) {
            return 0;
        }
        boolean found = false;
        for (Season season : seasons) {
            if (found) {
                return season.airedEpisodes > 0 ? season.number : 0;
            }
            if (season.number == next.season) {
                if (season.watchedEpisodes == 0) {
                    return season.number;
                }
                if (unwatched(season, today).size() > 2) {
                    return 0;
                }
                found = true;
            }
        }
        return 0;
    }

    /** Unwatched episodes from the first season up to and including the given one. */
    List<Episode> unwatchedUpTo(Episode last, String today) {
        List<Episode> result = new ArrayList<>();
        for (Season season : seasons) {
            for (Episode episode : unwatched(season, today)) {
                if (episode.season < last.season
                        || episode.season == last.season && episode.number <= last.number) {
                    result.add(episode);
                }
            }
        }
        return result;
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
        JSONObject membership = tv.optJSONObject("sourceMembership");
        JSONObject added = tv.optJSONObject("libraryAdded");
        return new SeriesInfo(
                tv.getInt("tmdbId"),
                tv.optInt("airedEpisodes"),
                tv.optInt("completedEpisodes"),
                next == null ? null : Episode.parse(next),
                text(tv, "lastWatchedAt"),
                membership != null && membership.optBoolean("scrobNextUp"),
                membership != null && membership.optBoolean("scrobWatchlist"),
                added == null ? null : new Added(
                        added.getString("addedAt"),
                        added.getInt("seasonNumber"),
                        added.getInt("episodeNumber"),
                        added.getInt("episodeCount")),
                seasons);
    }

    private static String text(JSONObject object, String name) throws JSONException {
        return object.has(name) && !object.isNull(name) ? object.getString(name) : "";
    }

    static final class Added implements Serializable {
        private static final long serialVersionUID = 1L;

        /** ISO time. */
        final String addedAt;
        final int season;
        final int episode;
        /** Episodes of the season that were added within a day; one means a single episode. */
        final int episodeCount;

        Added(String addedAt, int season, int episode, int episodeCount) {
            this.addedAt = addedAt;
            this.season = season;
            this.episode = episode;
            this.episodeCount = episodeCount;
        }

        boolean isSingleEpisode() {
            return episodeCount <= 1;
        }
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

        /** Whether the episode has aired and is not watched. Dates are ISO dates. */
        boolean canMark(String today) {
            return !watched && !airDate.isEmpty() && airDate.compareTo(today) <= 0;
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
