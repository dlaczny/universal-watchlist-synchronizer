package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

/** Optional facts that the filters, ratings, and search results use. A missing value is null. */
public final class TitleFacts implements Serializable {
    public static final TitleFacts NONE =
            new TitleFacts(null, List.of(), null, null, null, null, null, null, null, List.of());

    private static final long serialVersionUID = 1L;

    final Integer tmdbId;
    final List<String> genres;
    final Integer runtimeMinutes;
    final String language;
    final Boolean watched;
    final Double imdb;
    final Integer rottenTomatoes;
    final Integer metacritic;
    final Double letterboxd;
    final List<StreamingLink> links;

    public TitleFacts(
            Integer tmdbId,
            List<String> genres,
            Integer runtimeMinutes,
            String language,
            Boolean watched,
            Double imdb,
            Integer rottenTomatoes,
            Integer metacritic,
            Double letterboxd,
            List<StreamingLink> links) {
        this.tmdbId = tmdbId;
        this.genres = Collections.unmodifiableList(new ArrayList<>(genres));
        this.runtimeMinutes = runtimeMinutes;
        this.language = language;
        this.watched = watched;
        this.imdb = imdb;
        this.rottenTomatoes = rottenTomatoes;
        this.metacritic = metacritic;
        this.letterboxd = letterboxd;
        this.links = Collections.unmodifiableList(new ArrayList<>(links));
    }

    /** Mean of the known ratings on a scale of 0 to 100, or -1 without any. */
    double averageRating() {
        double sum = 0;
        int count = 0;
        for (Double rating : new Double[] {
                imdb == null ? null : imdb * 10,
                rottenTomatoes == null ? null : (double) rottenTomatoes,
                metacritic == null ? null : (double) metacritic,
                letterboxd == null ? null : letterboxd * 20}) {
            if (rating != null) {
                sum += rating;
                count++;
            }
        }
        return count == 0 ? -1 : sum / count;
    }

    /** Known ratings with their sources, at most the given number. */
    String ratingsSummary(int limit) {
        List<String> parts = new ArrayList<>();
        if (rottenTomatoes != null) {
            parts.add("Rotten Tomatoes " + rottenTomatoes + "%");
        }
        if (imdb != null) {
            parts.add(String.format(Locale.getDefault(), "IMDb %.1f", imdb));
        }
        if (metacritic != null) {
            parts.add("Metacritic " + metacritic);
        }
        if (letterboxd != null) {
            parts.add(String.format(Locale.getDefault(), "Letterboxd %.1f", letterboxd));
        }
        return String.join("  \u2022  ", parts.subList(0, Math.min(limit, parts.size())));
    }

    @Override
    public String toString() {
        return genres + "|" + runtimeMinutes + "|" + watched + "|" + ratingsSummary(4);
    }
}
