package com.watchlist.tv;

import java.text.Normalizer;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

/** Selects, orders, and searches the titles that the screens show. */
final class Catalog {
    static final String PLEX = "plex";
    static final String HBO = "hbo";
    static final String PRIME = "prime";
    static final String SKYSHOWTIME = "skyshowtime";
    static final String CRUNCHYROLL = "crunchyroll";

    static final String FILTER_ALL = "all";
    static final String FILTER_STREAMING = "streaming";
    static final String FILTER_PLEX_ONLY = "plex_only";
    static final String FILTER_UNAVAILABLE = "unavailable";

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
        List<String> candidates = new ArrayList<>(List.of(FILTER_ALL, FILTER_STREAMING));
        candidates.addAll(streamingServices(items));
        candidates.addAll(List.of(PLEX, FILTER_UNAVAILABLE, FILTER_PLEX_ONLY));
        List<String> filters = new ArrayList<>();
        for (String candidate : candidates) {
            if (!filter(items, candidate).isEmpty()) {
                filters.add(candidate);
            }
        }
        return filters;
    }

    /**
     * Number of watchlist titles outside Plex that would be on no service any more. Radarr starts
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

    static boolean matches(WatchlistItem item, String filter) {
        List<String> services = services(item);
        boolean plexOnly = WatchlistItem.MEMBERSHIP_PLEX_ONLY.equals(item.libraryMembership());
        switch (filter) {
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

    static List<WatchlistItem> filter(List<WatchlistItem> items, String filter) {
        List<WatchlistItem> result = new ArrayList<>();
        for (WatchlistItem item : items) {
            if (matches(item, filter)) {
                result.add(item);
            }
        }
        return result;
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
