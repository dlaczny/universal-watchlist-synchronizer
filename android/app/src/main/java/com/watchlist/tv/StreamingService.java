package com.watchlist.tv;

/** One subscription service that the user can switch on or off. */
final class StreamingService {
    final int providerId;
    final String name;
    boolean selected;

    StreamingService(int providerId, String name, boolean selected) {
        this.providerId = providerId;
        this.name = name;
        this.selected = selected;
    }
}
