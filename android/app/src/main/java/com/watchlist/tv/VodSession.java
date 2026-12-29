package com.watchlist.tv;

import java.util.Objects;

/** One title that plays in a streaming app, from its start until another title or the end. */
final class VodSession {
    private static final long MINIMUM_PLAYED_MS = 60 * 1000;
    private static final long MINIMUM_POSITION_MS = 10 * 60 * 1000;
    private static final int WATCHED_PERCENT = 90;
    /** A longer gap means that the device slept. */
    private static final long LONGEST_GAP_MS = 60 * 1000;

    final Fields fields;
    long positionMs;
    long durationMs;
    long playedMs;
    private long lastPlayingAt = -1;
    private boolean reported;

    VodSession(Fields fields) {
        this.fields = fields;
    }

    /** Returns whether the title is watched now, once. The time is any clock that only goes forward. */
    boolean update(boolean playing, long positionMs, long durationMs, long now) {
        if (lastPlayingAt >= 0 && now - lastPlayingAt <= LONGEST_GAP_MS) {
            playedMs += now - lastPlayingAt;
        }
        lastPlayingAt = playing ? now : -1;
        if (positionMs > 0) {
            this.positionMs = positionMs;
        }
        if (durationMs > 0) {
            this.durationMs = durationMs;
        }
        return this.durationMs > 0
                && this.positionMs * 100 >= this.durationMs * WATCHED_PERCENT
                && report();
    }

    /**
     * Returns whether the title should be reported when its playback ends. Without a length only the
     * backend can tell whether it was watched.
     */
    boolean end() {
        return durationMs <= 0 && positionMs >= MINIMUM_POSITION_MS && report();
    }

    private boolean report() {
        if (reported || playedMs < MINIMUM_PLAYED_MS) {
            return false;
        }
        reported = true;
        return true;
    }

    /** What the app says about the title. */
    static final class Fields {
        final String title;
        final String displayTitle;
        final String displaySubtitle;
        final String mediaId;
        final String date;

        Fields(String title, String displayTitle, String displaySubtitle, String mediaId, String date) {
            this.title = clean(title);
            this.displayTitle = clean(displayTitle);
            this.displaySubtitle = clean(displaySubtitle);
            this.mediaId = clean(mediaId);
            this.date = clean(date);
        }

        boolean isEmpty() {
            return title == null && displayTitle == null && mediaId == null;
        }

        private static String clean(String text) {
            return text == null || text.trim().isEmpty() ? null : text.trim();
        }

        @Override
        public boolean equals(Object other) {
            return other instanceof Fields
                    && Objects.equals(title, ((Fields) other).title)
                    && Objects.equals(displayTitle, ((Fields) other).displayTitle)
                    && Objects.equals(displaySubtitle, ((Fields) other).displaySubtitle)
                    && Objects.equals(mediaId, ((Fields) other).mediaId);
        }

        @Override
        public int hashCode() {
            return Objects.hash(title, displayTitle, displaySubtitle, mediaId);
        }
    }
}
