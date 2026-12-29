using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Api;

public static class CleanupEndpoints
{
    public static IEndpointRouteBuilder MapCleanupEndpoints(this IEndpointRouteBuilder endpoints,
        Func<WatchlistItemDto, WatchlistItemDto> toBackendImageUrls)
    {
        // Titles that will be removed, for the shelf, and titles that the user keeps.
        endpoints.MapGet("/api/cleanup", async (
            IWatchedCleanupRepository repository,
            IRemovalRequestRepository requestRepository,
            IOptions<CleanupOptions> options,
            TimeProvider timeProvider,
            WatchlistQueryService queryService,
            CancellationToken cancellationToken) =>
        {
            WatchedCleanupState state = await repository.GetAsync(cancellationToken);
            IReadOnlySet<string> kept = await repository.GetKeptAsync(cancellationToken);
            IReadOnlyList<RemovalRequest> requests = await requestRepository.GetRequestsAsync(cancellationToken);
            DateTimeOffset now = timeProvider.GetUtcNow();
            (string Key, string Title, long Bytes, DateTimeOffset RemoveAt)[] scheduled = requests
                .Select(title => (title.Key, title.Title, title.Bytes, title.RequestedAt + WatchedCleanupService.NoticePeriod))
                .Concat(state.Scheduled
                    .Where(title => !kept.Contains(ToKeepKey(title.Key))
                        && requests.All(request => request.Key != title.Key))
                    .Select(title => (title.Key, title.Title, title.Bytes, new[]
                    {
                        title.DueAt,
                        (title.NoticedAt ?? now) + WatchedCleanupService.NoticePeriod
                    }.Max())))
                .OrderBy(title => title.Item4)
                .ToArray();
            Dictionary<string, WatchlistItemDto> items = scheduled.Length == 0
                ? []
                : await GetItemsAsync(queryService, cancellationToken);
            return Results.Ok(new
            {
                enabled = options.Value.Enabled,
                kept,
                scheduled = scheduled.Select(title => new
                {
                    title.Key,
                    keepKey = ToKeepKey(title.Key),
                    title.Title,
                    title.Bytes,
                    title.RemoveAt,
                    item = items.TryGetValue(ToKeepKey(title.Key), out WatchlistItemDto? item)
                        ? toBackendImageUrls(item)
                        : null
                }),
                removed = state.Removed.Where(title => state.Scheduled.All(other => other.Key != title.Key))
            });
        });

        // Read-only view of what the rules say now. With sources=true it also searches the indexers.
        endpoints.MapGet("/api/cleanup/preview", async (
            bool? sources,
            WatchedCleanupService cleanup,
            CancellationToken cancellationToken) =>
        {
            CleanupPreview? preview = await cleanup.PreviewAsync(sources == true, cancellationToken);
            return preview is null
                ? Results.Json(new { error = "Titles cannot be read now." }, statusCode: StatusCodes.Status502BadGateway)
                : Results.Ok(new
                {
                    preview.TotalBytes,
                    preview.FreeBytes,
                    usedPercent = Math.Round(100 - 100d * preview.FreeBytes / preview.TotalBytes, 1),
                    titles = preview.Candidates.Select(candidate => new
                    {
                        candidate.Title.Key,
                        candidate.Title.Title,
                        candidate.Title.Bytes,
                        candidate.WatchedAt,
                        status = candidate.Status.ToString()
                    })
                });
        });

        endpoints.MapPut("/api/cleanup/kept", async (
            KeepRequest request,
            WatchedCleanupService cleanup,
            CancellationToken cancellationToken) =>
        {
            if (request.TmdbId <= 0 || request.MediaType is not ("movie" or "tv"))
            {
                return Results.BadRequest(new { error = "Invalid title." });
            }

            string key = $"{(request.MediaType == "tv" ? "series" : "movie")}:{request.TmdbId}";
            await cleanup.SetKeptAsync(key, request.Kept, cancellationToken);
            return Results.Ok(new { key, kept = request.Kept });
        });

        // Puts a movie, series, season, or episode on the shelf because the user chose to delete it.
        endpoints.MapPost("/api/cleanup/requests", async (
            RemovalRequestBody request,
            WatchedCleanupService cleanup,
            IOptions<CleanupOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (request.TmdbId <= 0
                || request.MediaType is not ("movie" or "tv")
                || request.MediaType == "movie" && request.SeasonNumber is not null
                || request.SeasonNumber is null && request.EpisodeNumber is not null)
            {
                return Results.BadRequest(new { error = "Invalid title." });
            }

            if (!options.Value.Enabled)
            {
                return Results.Ok(new { status = "disabled", files = 0 });
            }

            IReadOnlyList<RemovalRequest>? added = await cleanup.RequestAsync(
                new RemovalSelection(
                    request.MediaType == "movie", request.TmdbId, request.SeasonNumber, request.EpisodeNumber),
                cancellationToken);
            return Results.Ok(new
            {
                status = added is null ? "unavailable" : added.Count == 0 ? "no_files" : "scheduled",
                files = added?.Count ?? 0
            });
        });

        return endpoints;
    }

    private static string ToKeepKey(string key) => WatchedCleanupService.ToKeepKey(key);

    private static async Task<Dictionary<string, WatchlistItemDto>> GetItemsAsync(
        WatchlistQueryService queryService,
        CancellationToken cancellationToken)
    {
        HashSet<AvailabilityStatus> all = Enum.GetValues<AvailabilityStatus>().ToHashSet();
        List<WatchlistItemDto> items = [];
        foreach ((WatchlistCollection collection, TvBrowseState? state) in new (WatchlistCollection, TvBrowseState?)[]
        {
            (WatchlistCollection.Movie, null),
            (WatchlistCollection.Tv, TvBrowseState.Active),
            (WatchlistCollection.Tv, TvBrowseState.CaughtUp),
            (WatchlistCollection.Tv, TvBrowseState.Retired)
        })
        {
            items.AddRange(await queryService.GetItemsAsync(
                new WatchlistQuery(collection, all, WatchlistSort.AddedDescending, state),
                cancellationToken));
        }

        return items
            .Where(item => (item.Tv?.TmdbId ?? item.TmdbId) is not null)
            .GroupBy(item => item.Tv is null ? $"movie:{item.TmdbId}" : $"series:{item.Tv.TmdbId}")
            .ToDictionary(group => group.Key, group => group.First());
    }

    private sealed record RemovalRequestBody(string MediaType, int TmdbId, int? SeasonNumber, int? EpisodeNumber);

    private sealed record KeepRequest(string MediaType, int TmdbId, bool Kept);
}
