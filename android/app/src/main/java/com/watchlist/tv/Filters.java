package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

/** Filters and order that the user chose in Browse. */
final class Filters implements Serializable {
    enum Sort { NEWEST, TITLE, YEAR, RATING, SHORTEST }

    /** Upper limits of the running time groups; the last group has none. */
    static final int[] RUNTIME_LIMITS = {90, 120, 150, Integer.MAX_VALUE};

    private static final long serialVersionUID = 1L;

    Sort sort = Sort.NEWEST;
    final Set<String> genres = new LinkedHashSet<>();
    /** First year of the decade. */
    Integer decade;
    /** Index in {@link #RUNTIME_LIMITS}. */
    Integer runtime;
    Double rottenTomatoes;
    Double metacritic;
    Double letterboxd;
    Double imdb;
    String language;
    boolean unwatched;

    /** Number of active filters, without the order. */
    int count() {
        int count = genres.size() + (unwatched ? 1 : 0);
        for (Object value : new Object[] {decade, runtime, rottenTomatoes, metacritic, letterboxd, imdb, language}) {
            if (value != null) {
                count++;
            }
        }
        return count;
    }

    void clear() {
        sort = Sort.NEWEST;
        genres.clear();
        decade = null;
        runtime = null;
        rottenTomatoes = null;
        metacritic = null;
        letterboxd = null;
        imdb = null;
        language = null;
        unwatched = false;
    }

    boolean matches(WatchlistItem item) {
        TitleFacts facts = item.facts();
        return (genres.isEmpty() || !Collections.disjoint(genres, facts.genres))
                && (decade == null || item.year() != null && decadeOf(item.year()) == decade)
                && (runtime == null || facts.runtimeMinutes != null && runtimeGroup(facts.runtimeMinutes) == runtime)
                && atLeast(facts.rottenTomatoes, rottenTomatoes)
                && atLeast(facts.metacritic, metacritic)
                && atLeast(facts.letterboxd, letterboxd)
                && atLeast(facts.imdb, imdb)
                && (language == null || language.equals(facts.language))
                && (!unwatched || !Boolean.TRUE.equals(facts.watched));
    }

    /** Matching titles in the chosen order; the given order counts as newest first. */
    List<WatchlistItem> apply(List<WatchlistItem> items) {
        List<WatchlistItem> result = new ArrayList<>();
        for (WatchlistItem item : items) {
            if (matches(item)) {
                result.add(item);
            }
        }
        Comparator<WatchlistItem> order = order();
        if (order != null) {
            Collections.sort(result, order);
        }
        return result;
    }

    static int decadeOf(int year) {
        return year / 10 * 10;
    }

    static int runtimeGroup(int minutes) {
        int group = 0;
        while (minutes > RUNTIME_LIMITS[group]) {
            group++;
        }
        return group;
    }

    private Comparator<WatchlistItem> order() {
        switch (sort) {
            case TITLE:
                return (first, second) ->
                        Catalog.normalize(first.title()).compareTo(Catalog.normalize(second.title()));
            case YEAR:
                return (first, second) -> Integer.compare(orZero(second.year()), orZero(first.year()));
            case RATING:
                return (first, second) ->
                        Double.compare(second.facts().averageRating(), first.facts().averageRating());
            case SHORTEST:
                return (first, second) -> Integer.compare(
                        orMax(first.facts().runtimeMinutes), orMax(second.facts().runtimeMinutes));
            default:
                return null;
        }
    }

    private static boolean atLeast(Number value, Double minimum) {
        return minimum == null || value != null && value.doubleValue() >= minimum;
    }

    private static int orZero(Integer value) {
        return value == null ? 0 : value;
    }

    private static int orMax(Integer value) {
        return value == null ? Integer.MAX_VALUE : value;
    }
}
