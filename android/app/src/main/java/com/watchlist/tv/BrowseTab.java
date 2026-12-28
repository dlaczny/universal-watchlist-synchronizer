package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.List;

/** What the user chose in the movie tab or in the series tab. */
final class BrowseTab implements Serializable {
    private static final long serialVersionUID = 1L;

    final boolean series;
    final Filters filters = new Filters();
    String source;

    BrowseTab(boolean series) {
        this.series = series;
        source = series ? Catalog.SERIES_AVAILABLE : Catalog.FILTER_AVAILABLE;
    }

    /** Sources to choose from; those without titles are left out. */
    List<String> sources(List<WatchlistItem> items) {
        return series ? Catalog.seriesFilters(items) : Catalog.filters(of(items));
    }

    /** The titles that belong to this tab. */
    List<WatchlistItem> of(List<WatchlistItem> items) {
        List<WatchlistItem> result = new ArrayList<>();
        for (WatchlistItem item : items) {
            if (Catalog.isSeries(item) == series) {
                result.add(item);
            }
        }
        return result;
    }
}
