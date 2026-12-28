package com.watchlist.tv;

/** How far a requested title is in the download manager. */
final class DownloadStatus {
    static final String NONE = "none";
    static final String SEARCHING = "searching";
    static final String WAITING = "waiting";
    static final String DOWNLOADING = "downloading";
    static final String IMPORTING = "importing";
    static final String DOWNLOADED = "downloaded";

    final String state;
    /** Downloaded part in percent. */
    final int progress;
    final Integer minutesLeft;
    final boolean stalled;

    DownloadStatus(String state, int progress, Integer minutesLeft, boolean stalled) {
        this.state = state;
        this.progress = progress;
        this.minutesLeft = minutesLeft;
        this.stalled = stalled;
    }

    /** Whether the title was requested, so there is something to show instead of the button. */
    boolean isRequested() {
        return isActive() || DOWNLOADED.equals(state);
    }

    /** Whether the state can still change by itself. */
    boolean isActive() {
        return SEARCHING.equals(state)
                || WAITING.equals(state)
                || DOWNLOADING.equals(state)
                || IMPORTING.equals(state);
    }
}
