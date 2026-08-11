namespace Watchlist.Domain;

public sealed record TvShow(
    string Id,
    long? TraktId,
    int? TvdbId,
    int? TmdbId,
    string? ImdbId,
    TvIdentityStatus IdentityStatus,
    string Title,
    int? Year,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    string TraktStatus,
    bool InWatchlist,
    int AiredEpisodes,
    int CompletedEpisodes,
    TvEpisodeProgress? LastWatchedEpisode,
    TvEpisodeProgress? NextEpisode,
    IReadOnlyList<TvSeasonProgress> Seasons,
    IReadOnlyList<TvSpecialEpisodeIdentity> SpecialEpisodeIdentities,
    TvProviderAvailability Availability,
    TvLifecycleState LifecycleState,
    string? LastLifecycleEvent,
    long LifecycleVersion,
    int MissingScheduledConfirmations,
    DateTimeOffset AddedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset MetadataFetchedAt,
    string GenerationId,
    string? LegacySourceId)
{
    private IReadOnlyList<TvSeasonProgress> _seasons = Snapshot(Seasons);
    private IReadOnlyList<TvSpecialEpisodeIdentity> _specialEpisodeIdentities =
        Snapshot(SpecialEpisodeIdentities);

    public string SchemaVersion { get; init; } = "2";

    public string? SourceStatus { get; init; }

    public TvSourceMembership? SourceMembership { get; init; }

    public IReadOnlyList<TvSeasonProgress> Seasons
    {
        get => _seasons;
        init => _seasons = Snapshot(value);
    }

    public IReadOnlyList<TvSpecialEpisodeIdentity> SpecialEpisodeIdentities
    {
        get => _specialEpisodeIdentities;
        init => _specialEpisodeIdentities = Snapshot(value);
    }

    public static TvShow CreateV3(
        int tmdbId,
        int? tvdbId,
        string? imdbId,
        TvIdentityStatus identityStatus,
        string title,
        int? year,
        string? overview,
        string? posterUrl,
        string? backdropUrl,
        string sourceStatus,
        TvSourceMembership sourceMembership,
        int airedEpisodes,
        int completedEpisodes,
        TvEpisodeProgress? lastWatchedEpisode,
        TvEpisodeProgress? nextEpisode,
        IReadOnlyList<TvSeasonProgress> seasons,
        TvProviderAvailability availability,
        TvLifecycleState lifecycleState,
        string? lastLifecycleEvent,
        long lifecycleVersion,
        int missingScheduledConfirmations,
        DateTimeOffset addedAt,
        DateTimeOffset updatedAt,
        DateTimeOffset metadataFetchedAt,
        string generationId)
    {
        if (tmdbId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tmdbId));
        }

        ArgumentNullException.ThrowIfNull(sourceMembership);
        return new TvShow(
            $"tv-tmdb-{tmdbId}",
            null,
            tvdbId,
            tmdbId,
            imdbId,
            identityStatus,
            title,
            year,
            overview,
            posterUrl,
            backdropUrl,
            string.Empty,
            sourceMembership.ScrobWatchlist,
            airedEpisodes,
            completedEpisodes,
            lastWatchedEpisode,
            nextEpisode,
            seasons,
            [],
            availability,
            lifecycleState,
            lastLifecycleEvent,
            lifecycleVersion,
            missingScheduledConfirmations,
            addedAt,
            updatedAt,
            metadataFetchedAt,
            generationId,
            null)
        {
            SchemaVersion = "3",
            SourceStatus = sourceStatus,
            SourceMembership = sourceMembership
        };
    }

    private static IReadOnlyList<T> Snapshot<T>(IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Array.AsReadOnly(values.ToArray());
    }
}
