using Watchlist.Application;

namespace Watchlist.Api;

public static class WatchedEndpoints
{
    private const int MaximumEpisodes = 2000;

    public static IEndpointRouteBuilder MapWatchedEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/watched/episodes", (
            EpisodeHistoryRequest request,
            HttpContext context,
            CancellationToken cancellationToken) =>
            ChangeAsync(request, context, history => history.MarkWatchedAsync(request, cancellationToken)));
        endpoints.MapPost("/api/watched/episodes/undo", (
            EpisodeHistoryRequest request,
            HttpContext context,
            CancellationToken cancellationToken) =>
            ChangeAsync(request, context, history => history.UndoAsync(request, cancellationToken)));
        return endpoints;
    }

    private static async Task<IResult> ChangeAsync(
        EpisodeHistoryRequest request,
        HttpContext context,
        Func<EpisodeHistoryService, Task<EpisodeHistoryResult>> change)
    {
        if (request.TmdbId <= 0
            || request.Episodes is not { Count: > 0 and <= MaximumEpisodes }
            || request.Episodes.Any(episode => episode is not { SeasonNumber: > 0, Number: > 0 }))
        {
            return Results.BadRequest(new { error = "Invalid episodes." });
        }

        // The service exists only while Trakt is the source.
        EpisodeHistoryResult result = context.RequestServices.GetService<EpisodeHistoryService>() is { } history
            ? await change(history)
            : new EpisodeHistoryResult(EpisodeHistoryStatus.NotConnected, []);
        (string status, int code) = result.Status switch
        {
            EpisodeHistoryStatus.Saved => ("saved", StatusCodes.Status200OK),
            EpisodeHistoryStatus.NothingToChange => ("nothing_to_change", StatusCodes.Status200OK),
            EpisodeHistoryStatus.NotConnected => ("not_connected", StatusCodes.Status503ServiceUnavailable),
            _ => ("unavailable", StatusCodes.Status502BadGateway)
        };
        return Results.Json(new { status, episodes = result.Episodes }, statusCode: code);
    }
}
