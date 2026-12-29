using System.Globalization;
using Watchlist.Domain;

namespace Watchlist.Application;

/// <summary>
/// Provides read-only watchlist queries for clients.
/// </summary>
public sealed class WatchlistQueryService(
    IWatchlistReadRepository repository,
    IPlexMovieInventoryRepository plexRepository,
    ITvShowReadRepository tvRepository,
    IStreamingServiceSelectionRepository? serviceSelection = null,
    IMovieRatingsRepository? ratingsRepository = null,
    IMovieThemesRepository? themesRepository = null,
    ISeriesLinkClient? seriesLinkClient = null,
    ISeriesLibraryCache? seriesLibrary = null,
    RecentlyWatchedEpisodes? recentlyWatched = null,
    IWatchedCleanupRepository? cleanupRepository = null)
{
    private static readonly IReadOnlySet<AvailabilityStatus> AnyAvailability = new HashSet<AvailabilityStatus>
    {
        AvailabilityStatus.AvailableOnPlex,
        AvailabilityStatus.NotOnPlex,
        AvailabilityStatus.Unreleased,
        AvailabilityStatus.UnknownMatch
    };

    public WatchlistQueryService(IWatchlistReadRepository repository)
        : this(
            repository,
            NullPlexMovieInventoryRepository.Instance,
            NullTvShowReadRepository.Instance)
    {
    }

    public WatchlistQueryService(
        IWatchlistReadRepository repository,
        ITvShowReadRepository tvRepository)
        : this(repository, NullPlexMovieInventoryRepository.Instance, tvRepository)
    {
    }

    public WatchlistQueryService(
        IWatchlistReadRepository repository,
        IPlexMovieInventoryRepository plexRepository)
        : this(repository, plexRepository, NullTvShowReadRepository.Instance)
    {
    }

    /// <summary>
    /// Gets watchlist items filtered and sorted by backend-owned query controls.
    /// </summary>
    public async Task<IReadOnlyList<WatchlistItemDto>> GetItemsAsync(
        WatchlistQuery query,
        CancellationToken cancellationToken)
    {
        List<WatchlistItemDto> browseItems = [];
        IReadOnlyList<int>? selection = await GetSelectionAsync(cancellationToken);

        if (query.Collection is WatchlistCollection.All or WatchlistCollection.Movie)
        {
            IReadOnlyList<WatchlistItem> items = await repository.GetItemsAsync(cancellationToken);
            browseItems.AddRange(items
                .Where(item => item.MediaType == MediaType.Movie)
                .Where(item => query.Availability.Contains(item.AvailabilityStatus))
                .Select(item => ToDto(ApplySelection(item, selection))));
        }

        if (query.Collection is WatchlistCollection.All or WatchlistCollection.Tv)
        {
            PublishedTvGeneration? generation = await tvRepository.GetPublishedAsync(cancellationToken);
            EnsureSchemaV3(generation);
            if (query.Availability.Contains(AvailabilityStatus.UnknownMatch)
                || query.Availability.Contains(AvailabilityStatus.AvailableOnPlex))
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                IEnumerable<TvShow> shows = (generation?.Shows ?? []).Select(show => CompleteProgress(show, now));
                SeriesLibrary library = generation is null
                    ? SeriesLibrary.Empty
                    : await GetSeriesLibraryAsync(cancellationToken);
                TvBrowseState desiredState = query.Collection == WatchlistCollection.All
                    ? TvBrowseState.Active
                    : query.TvState ?? TvBrowseState.Active;
                browseItems.AddRange(shows
                    .Where(show => MatchesBrowseState(show, desiredState))
                    .Select(show => (Show: show, InLibrary: FindLibraryItem(library, show) is not null))
                    .Where(entry => query.Availability.Contains(entry.InLibrary
                        ? AvailabilityStatus.AvailableOnPlex
                        : AvailabilityStatus.UnknownMatch))
                    .Select(entry => ToTvDto(entry.Show, selection, library)));
            }
        }

        if (query.Availability.Contains(AvailabilityStatus.AvailableOnPlex))
        {
            IReadOnlyList<PlexMovieDto> unmatchedMovies =
                await plexRepository.GetUnmatchedMoviesAsync(cancellationToken);
            IEnumerable<PlexMovieDto> filteredPlexMovies = query.Collection == WatchlistCollection.Tv
                ? []
                : unmatchedMovies;

            browseItems.AddRange(filteredPlexMovies.Select(ToPlexOnlyDto));
        }

        IEnumerable<WatchlistItemDto> sortedItems = query.Sort switch
        {
            WatchlistSort.TitleAscending => browseItems.OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase),
            _ => browseItems.OrderByDescending(item => item.AddedAt)
        };

        return await AddMovieFactsAsync(sortedItems, cancellationToken);
    }

    /// <summary>Movies on the watchlist or in Plex, by TMDB ID.</summary>
    internal async Task<ILookup<int, WatchlistItemDto>> GetKnownMoviesAsync(CancellationToken cancellationToken)
    {
        return (await GetItemsAsync(
                new WatchlistQuery(WatchlistCollection.Movie, AnyAvailability, WatchlistSort.AddedDescending),
                cancellationToken))
            .Where(item => item.TmdbId is not null)
            .ToLookup(item => item.TmdbId!.Value);
    }

    /// <summary>TMDB IDs of movies that are watched in Plex or have a diary entry.</summary>
    internal async Task<HashSet<int>> GetWatchedMovieIdsAsync(CancellationToken cancellationToken)
    {
        IEnumerable<int> library = (await plexRepository.GetMoviesAsync(cancellationToken))
            .Where(movie => movie.Watched && movie.TmdbId is not null)
            .Select(movie => movie.TmdbId!.Value);
        IEnumerable<int> diary = cleanupRepository is null
            ? []
            : (await cleanupRepository.GetAsync(cancellationToken)).Diary.Select(movie => movie.TmdbId);
        return library.Concat(diary).ToHashSet();
    }

    /// <summary>Series that the user follows or followed, by TMDB ID.</summary>
    internal async Task<ILookup<int, WatchlistItemDto>> GetKnownSeriesAsync(CancellationToken cancellationToken)
    {
        List<WatchlistItemDto> series = [];
        foreach (TvBrowseState state in Enum.GetValues<TvBrowseState>())
        {
            series.AddRange(await GetItemsAsync(
                new WatchlistQuery(WatchlistCollection.Tv, AnyAvailability, WatchlistSort.AddedDescending, state),
                cancellationToken));
        }

        return series
            .Where(item => item.Tv is not null)
            .ToLookup(item => item.Tv!.TmdbId);
    }

    /// <summary>
    /// Gets a single watchlist item by identifier.
    /// </summary>
    public async Task<WatchlistItemDto?> GetItemAsync(string id, CancellationToken cancellationToken)
    {
        if (TryParsePublishedTvId(id))
        {
            PublishedTvGeneration? generation = await tvRepository
                .GetPublishedAsync(cancellationToken);
            EnsureSchemaV3(generation);
            TvShow? tvShow = generation?.Shows.SingleOrDefault(
                show => string.Equals(show.Id, id, StringComparison.Ordinal));
            tvShow = tvShow is null ? null : CompleteProgress(tvShow, DateTimeOffset.UtcNow);
            return tvShow is null ? null : ToTvDto(
                tvShow,
                await GetSelectionAsync(cancellationToken),
                await GetSeriesLibraryAsync(cancellationToken));
        }

        if (HasPublishedTvIdPrefix(id))
        {
            return null;
        }

        IReadOnlyList<WatchlistItem> items = await repository.GetItemsAsync(cancellationToken);
        WatchlistItem? item = items.FirstOrDefault(item => item.Id == id && item.MediaType == MediaType.Movie);

        if (item is not null)
        {
            return ToDto(ApplySelection(item, await GetSelectionAsync(cancellationToken)));
        }

        string? plexRatingKey = TryParsePlexMovieId(id);
        if (plexRatingKey is null)
        {
            return null;
        }

        PlexMovieDto? plexMovie = await plexRepository.GetMovieAsync(plexRatingKey, cancellationToken);
        return plexMovie is null ? null : ToPlexOnlyDto(plexMovie);
    }

    /// <summary>
    /// Gets detailed watchlist item information including detail fields and primary action.
    /// </summary>
    public async Task<WatchlistItemDetailsDto?> GetItemDetailsAsync(
        string id,
        CancellationToken cancellationToken)
    {
        if (TryParsePublishedTvId(id))
        {
            PublishedTvGeneration? generation = await tvRepository
                .GetPublishedAsync(cancellationToken);
            EnsureSchemaV3(generation);
            TvShow? tvShow = generation?.Shows.SingleOrDefault(
                show => string.Equals(show.Id, id, StringComparison.Ordinal));
            tvShow = tvShow is null ? null : CompleteProgress(tvShow, DateTimeOffset.UtcNow);
            return tvShow is null ? null : await GetTvDetailsAsync(tvShow, cancellationToken);
        }

        if (HasPublishedTvIdPrefix(id))
        {
            return null;
        }

        IReadOnlyList<WatchlistItem> items = await repository.GetItemsAsync(cancellationToken);
        WatchlistItem? item = items.FirstOrDefault(item => item.Id == id && item.MediaType == MediaType.Movie);
        if (item is not null)
        {
            PlexMovieDto? libraryMovie = item.AvailabilityStatus == AvailabilityStatus.AvailableOnPlex
                && !string.IsNullOrEmpty(item.PlexRatingKey)
                ? await plexRepository.GetMovieAsync(item.PlexRatingKey, cancellationToken)
                : null;
            return ToDetailsDto(ApplySelection(item, await GetSelectionAsync(cancellationToken))) with { PlexUrl = ToPlexUrl(libraryMovie) };
        }

        string? plexRatingKey = TryParsePlexMovieId(id);
        if (plexRatingKey is null)
        {
            return null;
        }

        PlexMovieDto? plexMovie = await plexRepository.GetMovieAsync(plexRatingKey, cancellationToken);
        return plexMovie is null ? null : ToPlexOnlyDetailsDto(plexMovie);
    }

    private async Task<IReadOnlyList<int>?> GetSelectionAsync(CancellationToken cancellationToken)
    {
        return serviceSelection is null ? null : await serviceSelection.GetAsync(cancellationToken);
    }

    /// <summary>
    /// Shows only the services that the user chose. Without a choice, the configured services stay.
    /// </summary>
    private static WatchlistItem ApplySelection(WatchlistItem item, IReadOnlyList<int>? selection)
    {
        return selection is null
            ? item
            : item with
            {
                OwnedServiceAvailability = StreamingServices.NamesOf(selection, item.SubscriptionProviderIds),
                StreamingLinks = item.StreamingLinks
                    .Where(link => selection.Contains(link.ProviderId))
                    .ToArray()
            };
    }

    private async Task<IReadOnlyList<WatchlistItemDto>> AddMovieFactsAsync(
        IEnumerable<WatchlistItemDto> items,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<int, StoredMovieRatings>? ratings = ratingsRepository is null
            ? null
            : await ratingsRepository.GetAllAsync(cancellationToken);
        IReadOnlyDictionary<int, MovieThemes>? themes = themesRepository is null
            ? null
            : await themesRepository.GetAllAsync(cancellationToken);
        ILookup<int, PlexMovieDto> library = (await plexRepository.GetMoviesAsync(cancellationToken))
            .Where(movie => movie.TmdbId is not null)
            .ToLookup(movie => movie.TmdbId!.Value);
        ILookup<int, DateTimeOffset> diary = (cleanupRepository is null
                ? []
                : (await cleanupRepository.GetAsync(cancellationToken)).Diary)
            .ToLookup(movie => movie.TmdbId, movie => movie.WatchedAt);

        return items
            .Select(item => item.TmdbId is not int tmdbId
                ? item
                : AddThemes(item, themes?.GetValueOrDefault(tmdbId), ratings?.GetValueOrDefault(tmdbId)?.Ratings) with
                {
                    Ratings = ratings?.GetValueOrDefault(tmdbId)?.Ratings,
                    Watched = item.AvailabilityStatus == "available_on_plex"
                        ? library[tmdbId].Any(movie => movie.Watched
                            // An older entry means that the movie was downloaded to be watched again.
                            || diary[tmdbId].Any(watchedAt => watchedAt >= movie.AddedAt))
                        : item.Watched,
                    LibraryAddedAt = item.LibraryAddedAt
                        ?? (item.AvailabilityStatus == "available_on_plex"
                            ? library[tmdbId].Max(movie => movie.AddedAt)
                            : null)
                })
            .ToList();
    }

    private static WatchlistItemDto AddThemes(WatchlistItemDto item, MovieThemes? themes, MovieRatings? ratings)
    {
        return themes is null
            ? item
            : item with
            {
                Moods = MoodShelves.Of(item.Genres, themes.Keywords, item.RuntimeMinutes, ratings),
                Saga = themes.SagaId is int sagaId && themes.SagaName is string sagaName
                    ? new MovieSagaDto(sagaId, sagaName, themes.ReleaseDate)
                    : null
            };
    }

    private async Task<WatchlistItemDetailsDto> GetTvDetailsAsync(TvShow show, CancellationToken cancellationToken)
    {
        IReadOnlyList<int>? selection = await GetSelectionAsync(cancellationToken);
        int[] providerIds = OfferedProviderIds(show, selection);
        IReadOnlyList<StreamingLink> links = seriesLinkClient is null || providerIds.Length == 0
            ? []
            : await seriesLinkClient.GetSeriesLinksAsync(
                new StreamingLinkRequest(
                    GetRequiredTmdbId(show),
                    [show.Title],
                    show.Availability.Region,
                    providerIds),
                show.NextEpisode?.SeasonNumber,
                show.NextEpisode?.EpisodeNumber,
                cancellationToken);
        SeriesLibrary library = await GetSeriesLibraryAsync(cancellationToken);
        string? libraryItem = FindLibraryItem(library, show);
        return ToTvDetailsDto(show, selection, libraryItem is not null) with
        {
            PlexUrl = libraryItem is null ? null : ToPlexUrl(library.ServerId, libraryItem),
            PlezyUrl = libraryItem is null || library.ServerId is null
                ? null
                : $"plezy://play?server={Uri.EscapeDataString(library.ServerId)}&id={Uri.EscapeDataString(libraryItem)}",
            StreamingLinks = links.Select(StreamingLinkDto.FromDomain).ToArray()
        };
    }

    /// <summary>Subscription services of the series or of the season to watch now.</summary>
    private static int[] OfferedProviderIds(TvShow show, IReadOnlyList<int>? selection)
    {
        return show.Availability.Offers
            .Concat(FindRelevantSeason(show)?.Availability.Offers ?? [])
            .Where(offer => offer.Category == TvProviderCategory.Flatrate)
            .Select(offer => offer.ProviderId)
            .Where(providerId => selection is null || selection.Contains(providerId))
            .Distinct()
            .Order()
            .ToArray();
    }

    private static string[] ToServiceNames(TvShow show, IReadOnlyList<int>? selection)
    {
        int[] providerIds = OfferedProviderIds(show, selection);
        return show.Availability.Offers
            .Concat(FindRelevantSeason(show)?.Availability.Offers ?? [])
            .Where(offer => providerIds.Contains(offer.ProviderId))
            .Select(offer => StreamingServices.Find(offer.ProviderId)?.Name ?? offer.ProviderName)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private TvShow CompleteProgress(TvShow show, DateTimeOffset now)
    {
        return TvNextEpisode.Complete(recentlyWatched?.Apply(show) ?? show, now);
    }

    private async Task<SeriesLibrary> GetSeriesLibraryAsync(CancellationToken cancellationToken)
    {
        return seriesLibrary is null ? SeriesLibrary.Empty : await seriesLibrary.GetAsync(cancellationToken);
    }

    /// <summary>Library key of the episode to watch now, or null when it is not in the library.</summary>
    private static string? FindLibraryItem(SeriesLibrary library, TvShow show)
    {
        TvEpisodeProgress? episode = show.NextEpisode ?? show.LastWatchedEpisode;
        return episode is null
            ? null
            : library.Episodes.GetValueOrDefault(
                new LibraryEpisode(GetRequiredTmdbId(show), episode.SeasonNumber, episode.EpisodeNumber))?.Key;
    }

    private static bool MatchesBrowseState(TvShow show, TvBrowseState state)
    {
        return (show.LifecycleState, state) switch
        {
            (TvLifecycleState.Active, TvBrowseState.Active) => true,
            (TvLifecycleState.CaughtUp, TvBrowseState.CaughtUp) => true,
            (TvLifecycleState.RetiredTerminal, TvBrowseState.Retired) => true,
            _ => false
        };
    }

    private static WatchlistItemDto ToTvDto(TvShow show, IReadOnlyList<int>? selection, SeriesLibrary library)
    {
        bool inLibrary = FindLibraryItem(library, show) is not null;
        return new WatchlistItemDto(
            show.Id,
            "tv",
            "scrob",
            GetRequiredTmdbId(show)
                .ToString(System.Globalization.CultureInfo.InvariantCulture),
            show.Title,
            show.Year,
            show.Overview,
            show.PosterUrl,
            show.BackdropUrl,
            ToReleaseStatus(show),
            inLibrary ? "available_on_plex" : "unknown_match",
            inLibrary ? "watchlist_and_plex" : "watchlist",
            false,
            false,
            [],
            ToServiceNames(show, selection),
            show.AddedAt,
            show.UpdatedAt)
        {
            Tv = ToTvBrowseDto(show) with { LibraryAdded = library.FindAdded(GetRequiredTmdbId(show)) }
        };
    }

    private static WatchlistItemDetailsDto ToTvDetailsDto(TvShow show, IReadOnlyList<int>? selection, bool inLibrary)
    {
        return new WatchlistItemDetailsDto(
            show.Id,
            "tv",
            "scrob",
            GetRequiredTmdbId(show)
                .ToString(System.Globalization.CultureInfo.InvariantCulture),
            show.Title,
            show.Year,
            show.Overview,
            show.PosterUrl,
            show.BackdropUrl,
            ToReleaseStatus(show),
            inLibrary ? "available_on_plex" : "unknown_match",
            inLibrary ? "watchlist_and_plex" : "watchlist",
            false,
            false,
            [],
            ToServiceNames(show, selection),
            show.AddedAt,
            show.UpdatedAt,
            [],
            null,
            null,
            null,
            null,
            "Unavailable",
            false,
            null)
        {
            Tv = ToTvDetailsDtoValue(show)
        };
    }

    private static int GetRequiredTmdbId(TvShow show)
    {
        if (show.TmdbId is not > 0)
        {
            throw new TvPublishedGenerationInvalidException("tv_query_show_identity_missing");
        }

        return show.TmdbId.Value;
    }

    private static TvBrowseDto ToTvBrowseDto(TvShow show)
    {
        TvSeasonProgress? relevantSeason = FindRelevantSeason(show);
        return new TvBrowseDto(
            3,
            GetRequiredTmdbId(show),
            ToApiValue(show.LifecycleState),
            show.LastLifecycleEvent,
            GetRequiredSourceStatus(show),
            ToSourceMembershipDto(show),
            ToApiValue(show.IdentityStatus),
            show.AiredEpisodes,
            show.CompletedEpisodes,
            ToEpisodeDto(show.NextEpisode),
            false,
            "unknown",
            ToProviderAvailabilityDto(show.Availability),
            AggregateRegularSeasonAvailability(show.Seasons),
            relevantSeason?.SeasonNumber,
            relevantSeason is null ? null : ToProviderAvailabilityDto(relevantSeason.Availability))
        {
            LastWatchedAt = show.Seasons.SelectMany(season => season.Episodes).Max(episode => episode.WatchedAt)
        };
    }

    private static TvDetailsDto ToTvDetailsDtoValue(TvShow show)
    {
        IReadOnlyList<TvSeasonProgressDto> seasons = show.Seasons
            .OrderBy(season => season.SeasonNumber)
            .Select(season => new TvSeasonProgressDto(
                season.SeasonNumber,
                season.AiredEpisodes,
                season.CompletedEpisodes,
                season.HasKnownFutureEpisode,
                "not_implemented",
                ToProviderAvailabilityDto(season.Availability),
                season.Episodes
                    .OrderBy(episode => episode.EpisodeNumber)
                    .Select(episode => ToEpisodeDto(episode)!)
                    .ToArray()))
            .ToArray();

        return new TvDetailsDto(
            3,
            GetRequiredTmdbId(show),
            ToApiValue(show.LifecycleState),
            show.LastLifecycleEvent,
            GetRequiredSourceStatus(show),
            ToSourceMembershipDto(show),
            ToApiValue(show.IdentityStatus),
            show.AiredEpisodes,
            show.CompletedEpisodes,
            ToEpisodeDto(show.LastWatchedEpisode),
            ToEpisodeDto(show.NextEpisode),
            ToProviderAvailabilityDto(show.Availability),
            AggregateRegularSeasonAvailability(show.Seasons),
            new TvDestinationStatusDto("unknown", "unknown", null),
            seasons);
    }

    private static TvSeasonProgress? FindRelevantSeason(TvShow show)
    {
        if (show.NextEpisode is not null)
        {
            return show.Seasons.SingleOrDefault(
                season => season.SeasonNumber == show.NextEpisode.SeasonNumber);
        }

        return show.Seasons
            .Where(season => season.SeasonNumber > 0 && season.AiredEpisodes > 0)
            .OrderByDescending(season => season.SeasonNumber)
            .FirstOrDefault();
    }

    private static TvEpisodeProgressDto? ToEpisodeDto(TvEpisodeProgress? episode)
    {
        return episode is null
            ? null
            : new TvEpisodeProgressDto(
                GetRequiredTmdbEpisodeId(episode),
                episode.SeasonNumber,
                episode.EpisodeNumber,
                episode.Title,
                episode.AiredAt,
                episode.Watched,
                episode.WatchedAt);
    }

    private static void EnsureSchemaV3(PublishedTvGeneration? generation)
    {
        if (generation is not null
            && !string.Equals(generation.Manifest.SchemaVersion, "3", StringComparison.Ordinal))
        {
            throw new TvPublishedGenerationInvalidException("tv_query_schema_v3_required");
        }
    }

    private static string GetRequiredSourceStatus(TvShow show)
    {
        if (string.IsNullOrWhiteSpace(show.SourceStatus))
        {
            throw new TvPublishedGenerationInvalidException("tv_query_source_status_missing");
        }

        return show.SourceStatus;
    }

    private static TvSourceMembershipDto ToSourceMembershipDto(TvShow show)
    {
        TvSourceMembership membership = show.SourceMembership
            ?? throw new TvPublishedGenerationInvalidException("tv_query_source_membership_missing");
        return new TvSourceMembershipDto(membership.ScrobWatchlist, membership.ScrobNextUp);
    }

    private static int GetRequiredTmdbEpisodeId(TvEpisodeProgress episode)
    {
        if (episode.TmdbEpisodeId is not > 0)
        {
            throw new TvPublishedGenerationInvalidException("tv_query_episode_identity_missing");
        }

        return episode.TmdbEpisodeId.Value;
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

    private static TvProviderAvailabilityDto ToProviderAvailabilityDto(TvProviderAvailability availability)
    {
        return new TvProviderAvailabilityDto(
            ToApiValue(availability.State),
            availability.Region,
            availability.FetchedAt,
            availability.Link,
            availability.Offers
                .OrderBy(offer => offer.Category)
                .ThenBy(offer => offer.ProviderId)
                .Select(offer => new TvProviderOfferDto(
                    offer.ProviderId,
                    offer.ProviderName,
                    ToApiValue(offer.Category),
                    offer.LogoUrl))
                .ToArray());
    }

    private static string ToReleaseStatus(TvShow show)
    {
        if (show.AiredEpisodes > 0)
        {
            return "released";
        }

        return show.NextEpisode?.AiredAt is DateTimeOffset airedAt
            && airedAt > DateTimeOffset.UtcNow
            ? "unreleased"
            : "unknown";
    }

    private static WatchlistItemDto ToDto(WatchlistItem item)
    {
        return new WatchlistItemDto(
            item.Id,
            ToApiValue(item.MediaType),
            ToApiValue(item.Source),
            item.SourceId,
            item.Title,
            item.Year,
            item.Overview,
            item.PosterUrl,
            item.BackdropUrl,
            ToApiValue(item.ReleaseStatus),
            ToApiValue(item.AvailabilityStatus),
            ToApiValue(MembershipFor(item)),
            item.VodReleaseKnown,
            item.ReleasedOnVod,
            item.VodRegions,
            item.OwnedServiceAvailability,
            item.AddedAt,
            item.UpdatedAt)
        {
            // Letterboxd movies use their TMDB ID as source ID.
            TmdbId = GetTmdbId(item),
            Genres = NullIfEmpty(item.Genres),
            RuntimeMinutes = item.RuntimeMinutes,
            OriginalLanguage = item.OriginalLanguage
        };
    }

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> values)
    {
        return values.Count == 0 ? null : values;
    }

    private static WatchlistItemDetailsDto ToDetailsDto(WatchlistItem item)
    {
        WatchlistPrimaryAction action = WatchlistPrimaryActionMapper.FromAvailability(item.AvailabilityStatus);

        return new WatchlistItemDetailsDto(
            item.Id,
            ToApiValue(item.MediaType),
            ToApiValue(item.Source),
            item.SourceId,
            item.Title,
            item.Year,
            item.Overview,
            item.PosterUrl,
            item.BackdropUrl,
            ToApiValue(item.ReleaseStatus),
            ToApiValue(item.AvailabilityStatus),
            ToApiValue(MembershipFor(item)),
            item.VodReleaseKnown,
            item.ReleasedOnVod,
            item.VodRegions,
            item.OwnedServiceAvailability,
            item.AddedAt,
            item.UpdatedAt,
            item.Genres,
            item.RuntimeMinutes,
            item.OriginalLanguage,
            item.TmdbVoteAverage,
            item.TmdbVoteCount,
            action.Label,
            action.Enabled,
            action.Target)
        {
            StreamingLinks = item.StreamingLinks
                .Select(StreamingLinkDto.FromDomain)
                .ToArray()
        };
    }

    internal static int? GetTmdbId(WatchlistItem item)
    {
        return item.Source == WatchlistSource.Letterboxd
            && int.TryParse(item.SourceId, CultureInfo.InvariantCulture, out int tmdbId)
                ? tmdbId
                : null;
    }

    private static WatchlistItemDto ToPlexOnlyDto(PlexMovieDto movie)
    {
        DateTimeOffset timestamp = movie.LastSeenAt == default
            ? DateTimeOffset.UnixEpoch
            : movie.LastSeenAt;

        return new WatchlistItemDto(
            ToPlexMovieId(movie.RatingKey),
            "movie",
            "plex",
            movie.RatingKey,
            movie.Title,
            movie.Year,
            movie.Summary,
            ToPlexImageUrl(movie, "poster", movie.PosterPath),
            ToPlexImageUrl(movie, "backdrop", movie.BackdropPath),
            "unknown",
            "available_on_plex",
            "plex_only",
            false,
            false,
            [],
            ["plex"],
            timestamp,
            timestamp)
        {
            TmdbId = movie.TmdbId,
            Genres = NullIfEmpty(movie.Genres),
            RuntimeMinutes = movie.RuntimeMinutes,
            Watched = movie.Watched,
            LibraryAddedAt = movie.AddedAt
        };
    }

    private static WatchlistItemDetailsDto ToPlexOnlyDetailsDto(PlexMovieDto movie)
    {
        DateTimeOffset timestamp = movie.LastSeenAt == default
            ? DateTimeOffset.UnixEpoch
            : movie.LastSeenAt;

        return new WatchlistItemDetailsDto(
            ToPlexMovieId(movie.RatingKey),
            "movie",
            "plex",
            movie.RatingKey,
            movie.Title,
            movie.Year,
            movie.Summary,
            ToPlexImageUrl(movie, "poster", movie.PosterPath),
            ToPlexImageUrl(movie, "backdrop", movie.BackdropPath),
            "unknown",
            "available_on_plex",
            "plex_only",
            false,
            false,
            [],
            ["plex"],
            timestamp,
            timestamp,
            movie.Genres,
            movie.RuntimeMinutes,
            null,
            null,
            null,
            "Unavailable",
            false,
            null)
        {
            PlexUrl = ToPlexUrl(movie)
        };
    }

    // Current Plex apps ignore the older plex://preplay and plex://server links.
    private static string? ToPlexUrl(PlexMovieDto? movie)
    {
        return movie is null ? null : ToPlexUrl(movie.ServerId, movie.RatingKey);
    }

    private static string? ToPlexUrl(string? serverId, string ratingKey)
    {
        return string.IsNullOrEmpty(serverId)
            ? null
            : $"plex://libraries/{Uri.EscapeDataString(serverId)}/unmatched/"
                + Uri.EscapeDataString($"/library/metadata/{ratingKey}");
    }

    private static string ToPlexMovieId(string ratingKey)
    {
        return $"plex-movie-{ratingKey}";
    }

    private static string? ToPlexImageUrl(PlexMovieDto movie, string kind, string? plexPath)
    {
        return string.IsNullOrWhiteSpace(plexPath)
            ? null
            : $"/api/images/plex/{Uri.EscapeDataString(movie.RatingKey)}/{kind}";
    }

    private static string? TryParsePlexMovieId(string id)
    {
        const string Prefix = "plex-movie-";
        return id.StartsWith(Prefix, StringComparison.Ordinal)
            ? id[Prefix.Length..]
            : null;
    }

    private static string ToApiValue(LibraryMembership membership)
    {
        return membership switch
        {
            LibraryMembership.Watchlist => "watchlist",
            LibraryMembership.WatchlistAndPlex => "watchlist_and_plex",
            LibraryMembership.PlexOnly => "plex_only",
            _ => "watchlist"
        };
    }

    private static LibraryMembership MembershipFor(WatchlistItem item)
    {
        return item.AvailabilityStatus == AvailabilityStatus.AvailableOnPlex
            ? LibraryMembership.WatchlistAndPlex
            : LibraryMembership.Watchlist;
    }

    private static string ToApiValue(MediaType mediaType)
    {
        return mediaType switch
        {
            MediaType.Movie => "movie",
            MediaType.TvShow => "tv",
            MediaType.Unspecified => "unspecified",
            _ => "unspecified"
        };
    }

    private static string ToApiValue(WatchlistSource source)
    {
        return source switch
        {
            WatchlistSource.Letterboxd => "letterboxd",
            WatchlistSource.Tmdb => "tmdb",
            WatchlistSource.Unspecified => "unspecified",
            _ => "unspecified"
        };
    }

    private static string ToApiValue(ReleaseStatus releaseStatus)
    {
        return releaseStatus switch
        {
            ReleaseStatus.Released => "released",
            ReleaseStatus.Unreleased => "unreleased",
            ReleaseStatus.Unknown => "unknown",
            _ => "unknown"
        };
    }

    private static string ToApiValue(AvailabilityStatus availabilityStatus)
    {
        return availabilityStatus switch
        {
            AvailabilityStatus.AvailableOnPlex => "available_on_plex",
            AvailabilityStatus.NotOnPlex => "not_on_plex",
            AvailabilityStatus.Unreleased => "unreleased",
            AvailabilityStatus.UnknownMatch => "unknown_match",
            AvailabilityStatus.Unspecified => "unspecified",
            _ => "unspecified"
        };
    }

    private static bool TryParsePublishedTvId(string id)
    {
        const string prefix = "tv-tmdb-";
        if (!id.StartsWith(prefix, StringComparison.Ordinal)
            || !int.TryParse(
                id.AsSpan(prefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int parsedTmdbId)
            || parsedTmdbId <= 0
            || !string.Equals(
                id,
                string.Concat(prefix, parsedTmdbId.ToString(CultureInfo.InvariantCulture)),
                StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static bool HasPublishedTvIdPrefix(string id)
    {
        return id.StartsWith("tv-tmdb-", StringComparison.Ordinal);
    }

    private static string ToApiValue(TvLifecycleState lifecycleState)
    {
        return lifecycleState switch
        {
            TvLifecycleState.Active => "active",
            TvLifecycleState.CaughtUp => "caught_up",
            TvLifecycleState.SourceRemoved => "source_removed",
            TvLifecycleState.TerminalCleanupPending => "terminal_cleanup_pending",
            TvLifecycleState.RetiredTerminal => "retired_terminal",
            _ => "unknown"
        };
    }

    private static string ToApiValue(TvIdentityStatus identityStatus)
    {
        return identityStatus switch
        {
            TvIdentityStatus.Verified => "verified",
            TvIdentityStatus.Missing => "missing",
            TvIdentityStatus.Conflict => "conflict",
            TvIdentityStatus.LegacyUnresolved => "legacy_unresolved",
            _ => "unknown"
        };
    }

    private static string ToApiValue(TvProviderState providerState)
    {
        return providerState switch
        {
            TvProviderState.Available => "available",
            TvProviderState.ConfirmedUnavailable => "confirmed_unavailable",
            TvProviderState.Unknown => "unknown",
            TvProviderState.Stale => "stale",
            _ => "unknown"
        };
    }

    private static string ToApiValue(TvProviderCategory category)
    {
        return category switch
        {
            TvProviderCategory.Flatrate => "flatrate",
            TvProviderCategory.Free => "free",
            TvProviderCategory.Ads => "ads",
            TvProviderCategory.Rent => "rent",
            TvProviderCategory.Buy => "buy",
            _ => "unknown"
        };
    }

    private enum LibraryMembership
    {
        Watchlist,
        WatchlistAndPlex,
        PlexOnly
    }

    private sealed class NullPlexMovieInventoryRepository : IPlexMovieInventoryRepository
    {
        public static readonly NullPlexMovieInventoryRepository Instance = new();

        private NullPlexMovieInventoryRepository()
        {
        }

        public Task<PlexInventoryApplyResult> ApplyMovieInventoryAsync(
            IReadOnlyList<PlexMovieDto> movies,
            IReadOnlySet<string> scannedSectionKeys,
            DateTimeOffset syncTime,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new PlexInventoryApplyResult(0, 0));
        }

        public Task<IReadOnlyList<PlexMovieDto>> GetMoviesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<PlexMovieDto>>([]);
        }

        public Task<IReadOnlyList<PlexMovieDto>> GetUnmatchedMoviesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<PlexMovieDto>>([]);
        }

        public Task<PlexMovieDto?> GetMovieAsync(string ratingKey, CancellationToken cancellationToken)
        {
            return Task.FromResult<PlexMovieDto?>(null);
        }

        public Task<IReadOnlyList<WatchlistItemWriteModel>> GetWatchlistMoviesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<WatchlistItemWriteModel>>([]);
        }

        public Task ApplyMatchUpdatesAsync(
            IReadOnlyList<PlexMovieMatchUpdate> updates,
            string completedStatus,
            DateTimeOffset completedAt,
            CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class NullTvShowReadRepository : ITvShowReadRepository
    {
        public static readonly NullTvShowReadRepository Instance = new();

        private NullTvShowReadRepository()
        {
        }

        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<PublishedTvGeneration?>(null);
        }

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
        {
            return Task.FromResult<TvShow?>(null);
        }
    }
}
