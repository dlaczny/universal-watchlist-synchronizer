package com.watchlist.tv;

import java.io.Serializable;

/** How much of a series the user has watched. */
final class SeriesProgress implements Serializable {
    private static final long serialVersionUID = 1L;

    final int completed;
    final int aired;
    /** Next episode to watch, or null when the backend does not know it. */
    final Integer nextSeason;
    final Integer nextEpisode;

    SeriesProgress(int completed, int aired, Integer nextSeason, Integer nextEpisode) {
        this.completed = completed;
        this.aired = aired;
        this.nextSeason = nextSeason;
        this.nextEpisode = nextEpisode;
    }

    @Override
    public String toString() {
        return completed + "/" + aired + "/" + nextSeason + "/" + nextEpisode;
    }
}
