package com.watchlist.tv;

public final class WatchlistConfig {
    private static final int MIN_GRID_COLUMNS = 5;
    private static final int MAX_GRID_COLUMNS = 9;
    private static final int MIN_HANDHELD_GRID_COLUMNS = 3;
    private static final int HANDHELD_TILE_STRIDE_DP = 130;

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

    public static int gridColumns() {
        return clampGridColumns(BuildConfig.WATCHLIST_GRID_COLUMNS);
    }

    /** Poster columns on phones and tablets, which use the full width in dp. */
    static int handheldGridColumns(int usableWidthDp) {
        return Math.max(
                MIN_HANDHELD_GRID_COLUMNS,
                Math.min(MAX_GRID_COLUMNS, usableWidthDp / HANDHELD_TILE_STRIDE_DP));
    }

    static int clampGridColumns(int value) {
        if (value < MIN_GRID_COLUMNS) {
            return MIN_GRID_COLUMNS;
        }
        if (value > MAX_GRID_COLUMNS) {
            return MAX_GRID_COLUMNS;
        }
        return value;
    }

    static int effectiveGridColumns(int preferredColumns, int availableWidth, int tileStride) {
        return effectiveGridColumns(preferredColumns, availableWidth, tileStride, 0);
    }

    static int effectiveGridColumns(int preferredColumns, int availableWidth, int tileStride, int reservedGutter) {
        if (tileStride <= 0) {
            return clampGridColumns(preferredColumns);
        }

        int fittingWidth = Math.max(0, availableWidth - Math.max(0, reservedGutter));
        int fittingColumns = Math.max(1, fittingWidth / tileStride);
        return Math.min(clampGridColumns(preferredColumns), fittingColumns);
    }
}
