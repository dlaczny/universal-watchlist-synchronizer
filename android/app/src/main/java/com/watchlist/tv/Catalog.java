package com.watchlist.tv;

import java.text.Normalizer;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

/** Selects, orders, and searches the titles that the screens show. */
final class Catalog {
    static final String PLEX = "plex";
    static final String HBO = "hbo";
    static final String PRIME = "prime";
    static final String SKYSHOWTIME = "skyshowtime";
    static final String CRUNCHYROLL = "crunchyroll";

    static final String FILTER_AVAILABLE = "available";
    /** Films and series by the time when Plex got the film or the newest episode. */
    static final String FILTER_RECENT = "recent";
    static final String FILTER_ALL = "all";
    static final String FILTER_STREAMING = "streaming";
    static final String FILTER_PLEX_ONLY = "plex_only";
    static final String FILTER_UNAVAILABLE = "unavailable";
    /** Films that were already watched. They are left out of every other filter, but search finds them. */
    static final String FILTER_WATCHED = "watched";
    /** Series from both Trakt sections: started ones with a next episode, and the watchlist. */
    static final String SERIES = "series";
    static final String SERIES_CONTINUE = "series:continue";
    static final String SERIES_WATCHLIST = "series:watchlist";
    static final String SERIES_AVAILABLE = "series:available";
    static final String SERIES_UNAVAILABLE = "series:unavailable";

    private static final String MOOD_PREFIX = "mood:";
    private static final String SAGA_PREFIX = "saga:";
    private static final int SHELF_MINIMUM = 3;
    private static final int SAGA_MINIMUM = 2;

    private static final List<String> MOODS = List.of(
            "mood:dark_scifi", "mood:light_comedy", "mood:suspense", "mood:mind_bending",
            "mood:true_story", "mood:short_evening");

    /** Streaming services in display order; services without a constant follow them. */
    private static final List<String> SERVICE_ORDER = List.of(HBO, PRIME, SKYSHOWTIME, CRUNCHYROLL);

    private static final String AVAILABLE_ON_PLEX = "available_on_plex";

    private Catalog() {
    }

    /** Services on which the title can be watched now, Plex first. */
    static List<String> services(WatchlistItem item) {
        Set<String> services = new LinkedHashSet<>();
        if (AVAILABLE_ON_PLEX.equals(item.availabilityStatus())) {
            services.add(PLEX);
        }
        for (String provider : item.ownedServiceAvailability()) {
            services.add(serviceKey(provider));
        }
        return new ArrayList<>(services);
    }

    /** Streaming services that have at least one title now, without Plex. */
    static List<String> streamingServices(List<WatchlistItem> items) {
        Set<String> present = new LinkedHashSet<>();
        for (WatchlistItem item : items) {
            present.addAll(services(item));
        }
        present.remove(PLEX);
        Set<String> ordered = new LinkedHashSet<>(SERVICE_ORDER);
        ordered.retainAll(present);
        ordered.addAll(present);
        return new ArrayList<>(ordered);
    }

    /** Filters in display order; those without titles are left out. */
    static List<String> filters(List<WatchlistItem> items) {
        List<String> candidates = new ArrayList<>(List.of(FILTER_AVAILABLE, FILTER_STREAMING));
        candidates.addAll(streamingServices(items));
        candidates.addAll(List.of(PLEX, FILTER_PLEX_ONLY));
        candidates.addAll(moods(items));
        candidates.addAll(sagas(items));
        candidates.addAll(List.of(FILTER_ALL, FILTER_UNAVAILABLE, FILTER_WATCHED));
        return withTitles(items, candidates);
    }

    /** Filters of the series, in display order; those without titles are left out. */
    static List<String> seriesFilters(List<WatchlistItem> items) {
        return withTitles(items, List.of(
                SERIES_AVAILABLE, SERIES_CONTINUE, SERIES_WATCHLIST, SERIES, SERIES_UNAVAILABLE));
    }

    private static List<String> withTitles(List<WatchlistItem> items, List<String> candidates) {
        List<String> filters = new ArrayList<>();
        for (String candidate : candidates) {
            if (!filter(items, candidate).isEmpty()) {
                filters.add(candidate);
            }
        }
        return filters;
    }

    /** Mood shelves with enough titles that can be watched now. */
    static List<String> moods(List<WatchlistItem> items) {
        List<String> moods = new ArrayList<>();
        for (String mood : MOODS) {
            if (filter(items, mood).size() >= SHELF_MINIMUM) {
                moods.add(mood);
            }
        }
        return moods;
    }

    /** Film series with at least two titles, the longest first. */
    static List<String> sagas(List<WatchlistItem> items) {
        Map<String, Integer> sizes = new LinkedHashMap<>();
        for (WatchlistItem item : items) {
            if (item.facts().sagaId != null && !isWatched(item)) {
                String key = SAGA_PREFIX + item.facts().sagaId;
                Integer size = sizes.get(key);
                sizes.put(key, size == null ? 1 : size + 1);
            }
        }
        List<String> sagas = new ArrayList<>();
        for (Map.Entry<String, Integer> saga : sizes.entrySet()) {
            if (saga.getValue() >= SAGA_MINIMUM) {
                sagas.add(saga.getKey());
            }
        }
        Collections.sort(sagas, (first, second) -> sizes.get(second) - sizes.get(first));
        return sagas;
    }

    static boolean isShelf(String filter) {
        return filter.startsWith(MOOD_PREFIX) || filter.startsWith(SAGA_PREFIX);
    }

    /** Name of the film series behind the filter, or null for another filter. */
    static String sagaName(List<WatchlistItem> items, String filter) {
        if (filter.startsWith(SAGA_PREFIX)) {
            for (WatchlistItem item : items) {
                if (matches(item, filter)) {
                    return item.facts().sagaName;
                }
            }
        }
        return null;
    }

    /**
     * Number of watchlist movies outside Plex that would be on no service any more. Radarr starts
     * to download these.
     */
    static int titlesLosingEveryService(List<WatchlistItem> items, List<StreamingService> chosen) {
        Set<String> kept = new LinkedHashSet<>();
        for (StreamingService service : chosen) {
            if (service.selected) {
                kept.add(serviceKey(service.name));
            }
        }
        int count = 0;
        for (WatchlistItem item : items) {
            List<String> services = services(item);
            if (matches(item, FILTER_STREAMING) && !services.contains(PLEX) && Collections.disjoint(services, kept)) {
                count++;
            }
        }
        return count;
    }

    static String serviceKey(String providerName) {
        String provider = providerName.trim().toLowerCase(Locale.ROOT);
        switch (provider) {
            case "amazon prime video":
            case "prime video":
                return PRIME;
            case "max":
            case "hbo max":
                return HBO;
            default:
                return provider;
        }
    }

    private static boolean isWatched(WatchlistItem item) {
        return item.series() == null && Boolean.TRUE.equals(item.facts().watched);
    }

    static boolean matches(WatchlistItem item, String filter) {
        if (isWatched(item) || FILTER_WATCHED.equals(filter)) {
            return isWatched(item) && FILTER_WATCHED.equals(filter);
        }
        if (FILTER_RECENT.equals(filter)) {
            return !libraryAddedAt(item).isEmpty();
        }
        // Films and series have separate rows and filters.
        if (filter.startsWith(SERIES) || item.series() != null) {
            return item.series() != null && matchesSeries(item, filter);
        }
        List<String> services = services(item);
        if (filter.startsWith(SAGA_PREFIX)) {
            return filter.equals(SAGA_PREFIX + item.facts().sagaId);
        }
        if (filter.startsWith(MOOD_PREFIX)) {
            return !services.isEmpty()
                    && item.facts().moods.contains(filter.substring(MOOD_PREFIX.length()));
        }
        boolean plexOnly = WatchlistItem.MEMBERSHIP_PLEX_ONLY.equals(item.libraryMembership());
        switch (filter) {
            case FILTER_AVAILABLE:
                return !services.isEmpty();
            case FILTER_ALL:
                return !plexOnly;
            case FILTER_STREAMING:
                return services.size() > (services.contains(PLEX) ? 1 : 0);
            case FILTER_PLEX_ONLY:
                return plexOnly;
            case FILTER_UNAVAILABLE:
                return services.isEmpty();
            default:
                return services.contains(filter);
        }
    }

    private static boolean matchesSeries(WatchlistItem item, String filter) {
        SeriesInfo series = item.series();
        switch (filter) {
            case SERIES:
                return series.isListed();
            case SERIES_CONTINUE:
                return series.inProgress;
            case SERIES_WATCHLIST:
                return series.onWatchlist;
            case SERIES_AVAILABLE:
                return series.isListed() && !services(item).isEmpty();
            case SERIES_UNAVAILABLE:
                return series.isListed() && services(item).isEmpty();
            default:
                return false;
        }
    }

    /** ISO time when Plex got the film or the newest episode, or an empty text. */
    private static String libraryAddedAt(WatchlistItem item) {
        if (item.series() != null) {
            return item.series().added == null ? "" : item.series().added.addedAt;
        }
        return item.facts().libraryAddedAt;
    }

    static boolean isSeries(WatchlistItem item) {
        return "tv".equals(item.mediaType());
    }

    /** Matching titles; the available films from the watchlist come before the rest of Plex. */
    static List<WatchlistItem> filter(List<WatchlistItem> items, String filter) {
        List<WatchlistItem> result = new ArrayList<>();
        List<WatchlistItem> later = new ArrayList<>();
        for (WatchlistItem item : items) {
            if (matches(item, filter)) {
                boolean last = FILTER_AVAILABLE.equals(filter) && matches(item, FILTER_PLEX_ONLY);
                (last ? later : result).add(item);
            }
        }
        result.addAll(later);
        if (FILTER_RECENT.equals(filter)) {
            Collections.sort(result, (first, second) -> libraryAddedAt(second).compareTo(libraryAddedAt(first)));
        } else if (filter.startsWith(SAGA_PREFIX)) {
            Collections.sort(result, (first, second) -> releaseKey(first).compareTo(releaseKey(second)));
        } else if (filter.startsWith(SERIES)) {
            // The series watched last comes first. The others follow, those that can be watched now first.
            Collections.sort(result, (first, second) -> {
                int order = second.series().lastWatchedAt.compareTo(first.series().lastWatchedAt);
                return order != 0
                        ? order
                        : Boolean.compare(services(first).isEmpty(), services(second).isEmpty());
            });
        }
        return result;
    }

    /** Titles without a date come last. */
    private static String releaseKey(WatchlistItem item) {
        String date = item.facts().releaseDate;
        return date != null ? date : item.year() == null ? "9999" : item.year() + "-99";
    }

    /** Titles that contain every word of the query; titles that start with the query come first. */
    static List<WatchlistItem> search(List<WatchlistItem> items, String query) {
        String normalizedQuery = normalize(query);
        if (normalizedQuery.isEmpty()) {
            return List.of();
        }

        List<WatchlistItem> starting = new ArrayList<>();
        List<WatchlistItem> containing = new ArrayList<>();
        for (WatchlistItem item : items) {
            String title = normalize(item.title());
            String searchable = item.year() == null ? title : title + " " + item.year();
            if (title.startsWith(normalizedQuery)) {
                starting.add(item);
            } else if (containsEveryWord(searchable, normalizedQuery)) {
                containing.add(item);
            }
        }
        starting.addAll(containing);
        return starting;
    }

    /** Local results first, then the backend's results that are not among them. */
    static List<WatchlistItem> merge(List<WatchlistItem> local, List<WatchlistItem> remote) {
        List<WatchlistItem> merged = new ArrayList<>(local);
        Set<String> ids = new LinkedHashSet<>();
        for (WatchlistItem item : local) {
            ids.add(identity(item));
        }
        for (WatchlistItem item : remote) {
            if (ids.add(identity(item))) {
                merged.add(item);
            }
        }
        return merged;
    }

    /** The same movie has another ID in each search. */
    private static String identity(WatchlistItem item) {
        return item.facts().tmdbId == null ? item.id() : item.mediaType() + item.facts().tmdbId;
    }

    /** One watchable watchlist title for the day; it changes daily and needs artwork. */
    static WatchlistItem pickForDay(List<WatchlistItem> items, long day) {
        List<WatchlistItem> candidates = new ArrayList<>();
        for (WatchlistItem item : items) {
            if (matches(item, FILTER_ALL)
                    && !services(item).isEmpty()
                    && item.backdropUrl() != null
                    && item.overview() != null) {
                candidates.add(item);
            }
        }
        // A step far from 1 keeps consecutive days from walking through the list in order.
        return candidates.isEmpty()
                ? null
                : candidates.get((int) (Math.abs(day * 7919L) % candidates.size()));
    }

    static String normalize(String value) {
        return Normalizer.normalize(value, Normalizer.Form.NFD)
                .replaceAll("\\p{M}", "")
                .replace('\u0142', 'l')
                .replace('\u0141', 'l')
                .toLowerCase(Locale.ROOT)
                .replaceAll("[^\\p{L}\\p{N}]+", " ")
                .trim();
    }

    private static boolean containsEveryWord(String text, String words) {
        for (String word : words.split(" ")) {
            if (!text.contains(word)) {
                return false;
            }
        }
        return true;
    }
}
