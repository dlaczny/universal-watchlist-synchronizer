package com.watchlist.tv;

import java.io.Serializable;
import java.util.List;

/** What the user chose in the movie tab or in the series tab. */
final class BrowseTab implements Serializable {
    private static final long serialVersionUID = 1L;

    final boolean series;
    final Filters filters = new Filters();
    String source;

    BrowseTab(boolean series) {
        this.series = series;
        source = firstSource();
    }

    String firstSource() {
        return series ? Catalog.SERIES : Catalog.FILTER_AVAILABLE;
    }

    /** What the tab can show, in display order. */
    List<String> sources(List<WatchlistItem> items) {
        return series ? Catalog.seriesFilters(items) : Catalog.filters(items);
    }
}
