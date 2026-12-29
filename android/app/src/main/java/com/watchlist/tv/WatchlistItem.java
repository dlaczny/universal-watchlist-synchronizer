package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

public final class WatchlistItem implements Serializable {
    public static final String MEMBERSHIP_WATCHLIST = "watchlist";
    public static final String MEMBERSHIP_WATCHLIST_AND_PLEX = "watchlist_and_plex";
    public static final String MEMBERSHIP_PLEX_ONLY = "plex_only";
    public static final String MEMBERSHIP_NONE = "not_on_watchlist";

    private static final long serialVersionUID = 1L;
    private final String id;
    private final String mediaType;
    private final String source;
    private final String sourceId;
    private final String title;
    private final Integer year;
    private final String overview;
    private final String posterUrl;
    private final String backdropUrl;
    private final String releaseStatus;
    private final String availabilityStatus;
    private final String libraryMembership;
    private final boolean vodReleaseKnown;
    private final boolean releasedOnVod;
    private final List<String> vodRegions;
    private final List<String> ownedServiceAvailability;
    private final String addedAt;
    private final String updatedAt;
    private final TitleFacts facts;
    private final SeriesInfo series;

    public WatchlistItem(
            String id,
            String mediaType,
            String source,
            String sourceId,
            String title,
            Integer year,
            String overview,
            String posterUrl,
            String backdropUrl,
            String releaseStatus,
            String availabilityStatus,
            String addedAt,
            String updatedAt) {
        this(
                id,
                mediaType,
                source,
                sourceId,
                title,
                year,
                overview,
                posterUrl,
                backdropUrl,
                releaseStatus,
                availabilityStatus,
                MEMBERSHIP_WATCHLIST,
                false,
                false,
                List.of(),
                List.of(),
                addedAt,
                updatedAt);
    }

    public WatchlistItem(
            String id,
            String mediaType,
            String source,
            String sourceId,
            String title,
            Integer year,
            String overview,
            String posterUrl,
            String backdropUrl,
            String releaseStatus,
            String availabilityStatus,
            boolean vodReleaseKnown,
            boolean releasedOnVod,
            List<String> vodRegions,
            List<String> ownedServiceAvailability,
            String addedAt,
            String updatedAt) {
        this(
                id,
                mediaType,
                source,
                sourceId,
                title,
                year,
                overview,
                posterUrl,
                backdropUrl,
                releaseStatus,
                availabilityStatus,
                MEMBERSHIP_WATCHLIST,
                vodReleaseKnown,
                releasedOnVod,
                vodRegions,
                ownedServiceAvailability,
                addedAt,
                updatedAt);
    }

    public WatchlistItem(
            String id,
            String mediaType,
            String source,
            String sourceId,
            String title,
            Integer year,
            String overview,
            String posterUrl,
            String backdropUrl,
            String releaseStatus,
            String availabilityStatus,
            String libraryMembership,
            boolean vodReleaseKnown,
            boolean releasedOnVod,
            List<String> vodRegions,
            List<String> ownedServiceAvailability,
            String addedAt,
            String updatedAt) {
        this(
                id, mediaType, source, sourceId, title, year, overview, posterUrl, backdropUrl,
                releaseStatus, availabilityStatus, libraryMembership, vodReleaseKnown, releasedOnVod,
                vodRegions, ownedServiceAvailability, addedAt, updatedAt, TitleFacts.NONE);
    }

    public WatchlistItem(
            String id,
            String mediaType,
            String source,
            String sourceId,
            String title,
            Integer year,
            String overview,
            String posterUrl,
            String backdropUrl,
            String releaseStatus,
            String availabilityStatus,
            String libraryMembership,
            boolean vodReleaseKnown,
            boolean releasedOnVod,
            List<String> vodRegions,
            List<String> ownedServiceAvailability,
            String addedAt,
            String updatedAt,
            TitleFacts facts) {
        this(
                id, mediaType, source, sourceId, title, year, overview, posterUrl, backdropUrl,
                releaseStatus, availabilityStatus, libraryMembership, vodReleaseKnown, releasedOnVod,
                vodRegions, ownedServiceAvailability, addedAt, updatedAt, facts, null);
    }

    public WatchlistItem(
            String id,
            String mediaType,
            String source,
            String sourceId,
            String title,
            Integer year,
            String overview,
            String posterUrl,
            String backdropUrl,
            String releaseStatus,
            String availabilityStatus,
            String libraryMembership,
            boolean vodReleaseKnown,
            boolean releasedOnVod,
            List<String> vodRegions,
            List<String> ownedServiceAvailability,
            String addedAt,
            String updatedAt,
            TitleFacts facts,
            SeriesInfo series) {
        this.id = id;
        this.mediaType = mediaType;
        this.source = source;
        this.sourceId = sourceId;
        this.title = title;
        this.year = year;
        this.overview = overview;
        this.posterUrl = posterUrl;
        this.backdropUrl = backdropUrl;
        this.releaseStatus = releaseStatus;
        this.availabilityStatus = availabilityStatus;
        this.libraryMembership = libraryMembership;
        this.vodReleaseKnown = vodReleaseKnown;
        this.releasedOnVod = releasedOnVod;
        this.vodRegions = Collections.unmodifiableList(new ArrayList<>(vodRegions));
        this.ownedServiceAvailability = Collections.unmodifiableList(new ArrayList<>(ownedServiceAvailability));
        this.addedAt = addedAt;
        this.updatedAt = updatedAt;
        this.facts = facts;
        this.series = series;
    }

    /** Progress through the series, or null for a film. */
    public SeriesInfo series() {
        return series;
    }

    public TitleFacts facts() {
        return facts;
    }

    /** Whether this is a search result or a popular title that is neither on the watchlist nor in Plex. */
    public boolean isOutsideLibrary() {
        return MEMBERSHIP_NONE.equals(libraryMembership);
    }

    public String id() {
        return id;
    }

    public String mediaType() {
        return mediaType;
    }

    public String source() {
        return source;
    }

    public String sourceId() {
        return sourceId;
    }

    public String title() {
        return title;
    }

    public Integer year() {
        return year;
    }

    public String overview() {
        return overview;
    }

    public String posterUrl() {
        return posterUrl;
    }

    public String backdropUrl() {
        return backdropUrl;
    }

    public String releaseStatus() {
        return releaseStatus;
    }

    public String availabilityStatus() {
        return availabilityStatus;
    }

    public String libraryMembership() {
        return libraryMembership;
    }

    public boolean vodReleaseKnown() {
        return vodReleaseKnown;
    }

    public boolean releasedOnVod() {
        return releasedOnVod;
    }

    public List<String> vodRegions() {
        return vodRegions;
    }

    public List<String> ownedServiceAvailability() {
        return ownedServiceAvailability;
    }

    public String addedAt() {
        return addedAt;
    }

    public String updatedAt() {
        return updatedAt;
    }
}
