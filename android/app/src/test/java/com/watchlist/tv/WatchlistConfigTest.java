package com.watchlist.tv;

import static org.junit.Assert.assertEquals;

import org.junit.Test;

public class WatchlistConfigTest {
    @Test
    public void normalizeBaseUrl_removesTrailingSlash() {
        assertEquals("http://localhost:5000", WatchlistConfig.normalizeBaseUrl("http://localhost:5000/"));
        assertEquals("http://localhost:5000", WatchlistConfig.normalizeBaseUrl("http://localhost:5000"));
    }

    @Test
    public void gridColumns_fitsWidthWithAtLeastThree() {
        assertEquals(3, WatchlistConfig.gridColumns(328, 118));
        assertEquals(6, WatchlistConfig.gridColumns(828, 132));
    }
}
