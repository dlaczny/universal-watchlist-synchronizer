package com.watchlist.tv;

public final class WatchlistConfig {
    private static final int MIN_COLUMNS = 3;

    private WatchlistConfig() {
    }

    public static String apiBaseUrl() {
        return normalizeBaseUrl(BuildConfig.WATCHLIST_API_BASE_URL);
    }

    public static String normalizeBaseUrl(String value) {
        if (value.endsWith("/")) {
            return value.substring(0, value.length() - 1);
        }

        return value;
    }

    /** Poster columns that fit the width, at least three. */
    static int gridColumns(int usableWidthDp, int tileWidthDp) {
        return Math.max(MIN_COLUMNS, usableWidthDp / tileWidthDp);
    }
}
