using Watchlist.Domain;

namespace Watchlist.Application;

public sealed class TvExportService(ITvGenerationRepository generationRepository) : ITvExportService
{
    public async Task<WorkerTvSnapshotDto?> GetTvSyncSnapshotAsync(
        CancellationToken cancellationToken)
    {
        PublishedTvGeneration? published = await generationRepository
            .GetPublishedAsync(cancellationToken);
        if (published is null)
        {
            return null;
        }

        TvGenerationManifest manifest = published.Manifest;
        if (!string.Equals(manifest.SchemaVersion, "3", StringComparison.Ordinal))
        {
            throw new TvPublishedGenerationInvalidException("tv_export_schema_v3_required");
        }

        WorkerTvDestinationSyncDto destinationSync = ToDestinationSync(manifest);
        if (!destinationSync.Capable)
        {
            throw new TvPublishedGenerationInvalidException("tv_export_generation_invalid");
        }

        return new WorkerTvSnapshotDto(
            "3",
            manifest.GenerationId,
            manifest.PublishedAt,
            manifest.CompletedAt,
            ToApiValue(manifest.Kind),
            manifest.WatchlistItemCount,
            manifest.CompletedHistoryItemCount,
            manifest.NextUpItemCount,
            false,
            destinationSync,
            manifest.HealthReasons,
            new WorkerTvPlexHistoryDto(false, false, null, null, null, null, null, null),
            published.Shows
                .OrderBy(show => GetRequiredTmdbId(show))
                .Select(show => ToShow(show, manifest.CompletedAt))
                .ToArray(),
            []);
    }

    private static WorkerTvShowDto ToShow(TvShow show, DateTimeOffset generatedAt)
    {
        if (!string.Equals(show.SchemaVersion, "3", StringComparison.Ordinal))
        {
            throw new TvPublishedGenerationInvalidException("tv_export_show_schema_invalid");
        }

        int tmdbId = GetRequiredTmdbId(show);
        TvSourceMembership membership = show.SourceMembership
            ?? throw new TvPublishedGenerationInvalidException("tv_export_source_membership_missing");
        if (string.IsNullOrWhiteSpace(show.SourceStatus))
        {
            throw new TvPublishedGenerationInvalidException("tv_export_source_status_missing");
        }

        WorkerTvSeasonDto[] seasons = show.Seasons
            .OrderBy(season => season.SeasonNumber)
            .Select(season => ToSeason(season, show.LifecycleState, generatedAt))
            .ToArray();
        if (seasons.Any(season => season.SeasonNumber <= 0))
        {
            throw new TvPublishedGenerationInvalidException("tv_export_regular_season_invalid");
        }

        bool activeOrCaughtUp = show.LifecycleState is
            TvLifecycleState.Active or TvLifecycleState.CaughtUp;
        bool hasVerifiedTvdbIdentity = show.IdentityStatus == TvIdentityStatus.Verified
            && show.TvdbId is > 0;
        List<string> blockers = [];
        if (!hasVerifiedTvdbIdentity && show.IdentityStatus == TvIdentityStatus.Conflict)
        {
            blockers.Add(TvBlockerCodes.IdentityConflict);
        }
        else if (!hasVerifiedTvdbIdentity)
        {
            blockers.Add(TvBlockerCodes.IdentityMissingTvdb);
        }

        string aggregateAvailability = AggregateRegularSeasonAvailability(show.Seasons);
        return new WorkerTvShowDto(
            tmdbId,
            show.TvdbId,
            show.ImdbId,
            show.Title,
            show.Year,
            ToApiValue(show.IdentityStatus),
            new TvSourceMembershipDto(membership.ScrobWatchlist, membership.ScrobNextUp),
            ToApiValue(show.LifecycleState),
            show.LifecycleVersion,
            show.SourceStatus,
            show.AiredEpisodes,
            show.CompletedEpisodes,
            ToNullableEpisode(show.LastWatchedEpisode, generatedAt),
            ToNullableEpisode(show.NextEpisode, generatedAt),
            activeOrCaughtUp && hasVerifiedTvdbIdentity,
            activeOrCaughtUp && hasVerifiedTvdbIdentity,
            membership.IsPresent && string.Equals(
                aggregateAvailability,
                "available",
                StringComparison.Ordinal),
            seasons,
            ToAvailability(show.Availability),
            aggregateAvailability,
            blockers);
    }

    private static WorkerTvSeasonDto ToSeason(
        TvSeasonProgress season,
        TvLifecycleState lifecycleState,
        DateTimeOffset generatedAt)
    {
        IReadOnlyList<WorkerTvEpisodeDto> episodes = season.Episodes
            .OrderBy(episode => episode.EpisodeNumber)
            .Select(episode => ToEpisode(episode, generatedAt))
            .ToArray();
        bool monitoredDesired = lifecycleState is TvLifecycleState.Active or TvLifecycleState.CaughtUp;
        return new WorkerTvSeasonDto(
            season.SeasonNumber,
            season.AiredEpisodes,
            season.CompletedEpisodes,
            monitoredDesired,
            episodes.Where(episode => episode.Aired && !episode.Watched)
                .Select(episode => episode.EpisodeNumber)
                .ToArray(),
            "not_authorized",
            ToAvailability(season.Availability),
            episodes);
    }

    private static WorkerTvDestinationSyncDto ToDestinationSync(TvGenerationManifest manifest)
    {
        List<string> blockers = [];
        if (!string.Equals(manifest.ValidationStatus, "valid", StringComparison.Ordinal))
        {
            blockers.Add("tv_generation_not_valid");
        }

        if (manifest.PublishedAt == default)
        {
            blockers.Add("tv_generation_unpublished");
        }

        if (manifest.ValidationFailureReasons.Count > 0)
        {
            blockers.Add("tv_generation_validation_failed");
        }

        string[] orderedBlockers = blockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(blocker => blocker, StringComparer.Ordinal)
            .ToArray();
        return new WorkerTvDestinationSyncDto(orderedBlockers.Length == 0, orderedBlockers);
    }

    private static WorkerTvEpisodeDto? ToNullableEpisode(
        TvEpisodeProgress? episode,
        DateTimeOffset generatedAt)
    {
        return episode is null ? null : ToEpisode(episode, generatedAt);
    }

    private static WorkerTvEpisodeDto ToEpisode(
        TvEpisodeProgress episode,
        DateTimeOffset generatedAt)
    {
        int tmdbEpisodeId = episode.TmdbEpisodeId.GetValueOrDefault();
        if (tmdbEpisodeId <= 0 || episode.SeasonNumber <= 0 || episode.EpisodeNumber <= 0)
        {
            throw new TvPublishedGenerationInvalidException("tv_export_episode_identity_missing");
        }

        return new WorkerTvEpisodeDto(
            tmdbEpisodeId,
            episode.SeasonNumber,
            episode.EpisodeNumber,
            episode.TvdbId,
            episode.Title,
            episode.AiredAt,
            episode.AiredAt is DateTimeOffset airedAt && airedAt <= generatedAt,
            episode.Watched,
            episode.WatchedAt,
            null,
            null,
            null);
    }

    private static int GetRequiredTmdbId(TvShow show)
    {
        if (show.TmdbId is not > 0)
        {
            throw new TvPublishedGenerationInvalidException("tv_export_show_identity_missing");
        }

        return show.TmdbId.Value;
    }

    private static string AggregateRegularSeasonAvailability(
        IReadOnlyList<TvSeasonProgress> seasons)
    {
        TvProviderState[] states = seasons
            .Where(season => season.SeasonNumber > 0)
            .Select(season => season.Availability.State)
            .ToArray();
        if (states.Contains(TvProviderState.Available))
        {
            return "available";
        }

        return states.Length > 0 && states.All(state => state == TvProviderState.ConfirmedUnavailable)
            ? "confirmed_unavailable"
            : "uncertain";
    }

    private static TvProviderAvailabilityDto ToAvailability(TvProviderAvailability availability)
    {
        return new TvProviderAvailabilityDto(
            availability.State switch
            {
                TvProviderState.Available => "available",
                TvProviderState.ConfirmedUnavailable => "confirmed_unavailable",
                TvProviderState.Stale => "stale",
                _ => "unknown"
            },
            availability.Region,
            availability.FetchedAt,
            availability.Link,
            availability.Offers.OrderBy(offer => offer.Category).ThenBy(offer => offer.ProviderId)
                .Select(offer => new TvProviderOfferDto(
                    offer.ProviderId,
                    offer.ProviderName,
                    offer.Category.ToString().ToLowerInvariant(),
                    offer.LogoUrl))
                .ToArray());
    }

    private static string ToApiValue(TvGenerationKind kind) => kind switch
    {
        TvGenerationKind.ScheduledFull => "scheduled_full",
        TvGenerationKind.ActivityFull => "activity_full",
        _ => "unknown"
    };

    private static string ToApiValue(TvIdentityStatus status) => status switch
    {
        TvIdentityStatus.Verified => "verified",
        TvIdentityStatus.Missing => "missing",
        TvIdentityStatus.Conflict => "conflict",
        TvIdentityStatus.LegacyUnresolved => "legacy_unresolved",
        _ => "unknown"
    };

    private static string ToApiValue(TvLifecycleState state) => state switch
    {
        TvLifecycleState.Active => "active",
        TvLifecycleState.CaughtUp => "caught_up",
        TvLifecycleState.SourceRemoved => "source_removed",
        TvLifecycleState.TerminalCleanupPending => "terminal_cleanup_pending",
        TvLifecycleState.RetiredTerminal => "retired_terminal",
        _ => "unknown"
    };
}
