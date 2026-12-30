using Watchlist.Application;

namespace Watchlist.Api;

public static class TraktEndpoints
{
    private const int MaximumImportedPlays = 5000;

    private const int MaximumImportedShows = 500;

    /// <summary>Maps the protected routes that connect and disconnect the one Trakt account.</summary>
    public static IEndpointRouteBuilder MapTraktEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder trakt = endpoints.MapGroup("/api/integrations/trakt")
            .AddEndpointFilter<SyncApiKeyFilter>();

        trakt.MapPost("/device/start", async (
            ITraktConnectionService connectionService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await connectionService.StartDeviceAsync(cancellationToken));
            }
            catch (TraktConnectionPendingException)
            {
                return ToError(
                    StatusCodes.Status409Conflict,
                    "trakt_connection_pending",
                    "A Trakt device authorization is already pending.");
            }
            catch (Exception exception) when (exception is TraktUnavailableException or TraktParseException)
            {
                return ToError(
                    StatusCodes.Status503ServiceUnavailable,
                    "trakt_unavailable",
                    "Trakt is temporarily unavailable.");
            }
            catch (TraktPersistenceUnavailableException)
            {
                return ToError(
                    StatusCodes.Status503ServiceUnavailable,
                    "trakt_persistence_unavailable",
                    "Trakt connection persistence is temporarily unavailable.");
            }
        });
        trakt.MapGet("/status", async (
            ITraktConnectionService connectionService,
            CancellationToken cancellationToken) =>
            Results.Ok(await connectionService.GetStatusAsync(cancellationToken)));
        trakt.MapDelete("/connection", async (
            ITraktConnectionService connectionService,
            CancellationToken cancellationToken) =>
            Results.Ok(await connectionService.DisconnectAsync(cancellationToken)));
        trakt.MapGet("/export", async (HttpContext context, CancellationToken cancellationToken) =>
            await ImportAsync(async () => await context.RequestServices.GetRequiredService<TraktExportService>()
                .ExportAsync(cancellationToken)));
        trakt.MapPost("/movies/import", async (
            PastMoviePlay[] plays,
            HttpContext context,
            CancellationToken cancellationToken,
            bool preview = true) =>
        {
            if (plays.Length is 0 or > MaximumImportedPlays || plays.Any(play => play is not { TmdbId: > 0 }))
            {
                return Results.BadRequest(new { error = "Invalid plays." });
            }

            return await ImportAsync(async () =>
                await context.RequestServices.GetRequiredService<MovieHistoryService>()
                    .ImportAsync(plays, preview, cancellationToken));
        });
        trakt.MapPost("/shows/import", async (
            PastShow[] shows,
            HttpContext context,
            CancellationToken cancellationToken,
            bool preview = true) =>
        {
            if (shows.Length is 0 or > MaximumImportedShows
                || shows.DistinctBy(show => show?.TmdbId).Count() != shows.Length
                || shows.Any(show => show is not { TmdbId: > 0, Watched: not null }
                    || (show.Watched.Count == 0 && !show.Abandoned)
                    || show.Watched.Any(part => part is not { From: > 0 }
                        || part.Season < 0
                        || part.To < part.From
                        || part.WatchedAt == default)))
            {
                return Results.BadRequest(new { error = "Invalid series." });
            }

            return await ImportAsync(async () =>
                (await context.RequestServices.GetRequiredService<ShowHistoryImportService>()
                    .ImportAsync(shows, preview, cancellationToken))
                .Select(show => new
                {
                    show.TmdbId,
                    show.Title,
                    status = show.Status.ToString(),
                    show.Added,
                    show.AlreadyWatched,
                    show.Missing,
                    show.Unwatched,
                    show.Seasons,
                    show.Specials
                }));
        });
        trakt.MapGet("/letterboxd", async (HttpContext context, CancellationToken cancellationToken) =>
            await ImportAsync(async () => await context.RequestServices.GetRequiredService<MovieMirrorService>()
                .RunAsync(preview: true, cancellationToken)));
        trakt.MapPost("/letterboxd/export", async (
            LetterboxdExport export,
            HttpContext context,
            CancellationToken cancellationToken,
            bool preview = true) =>
        {
            if (export is not { Watched: not null, Ratings: not null }
                || export.Watched.Count + export.Ratings.Count is 0 or > 2 * MaximumImportedPlays
                || export.Watched.Any(id => id <= 0)
                || export.Ratings.Any(rating => rating is not { TmdbId: > 0, Rating: >= 1 and <= 10 })
                || export.Ratings.DistinctBy(rating => rating.TmdbId).Count() != export.Ratings.Count)
            {
                return Results.BadRequest(new { error = "Invalid export." });
            }

            return await ImportAsync(async () =>
                await context.RequestServices.GetRequiredService<MovieMirrorService>()
                    .ImportAsync(export, preview, cancellationToken));
        });
        trakt.MapPost("/lists/{name}/items", async (
            string name,
            PersonalListItems items,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (items is not { Shows: not null, Movies: not null }
                || items.Shows.Count + items.Movies.Count is 0 or > MaximumImportedShows
                || items.Shows.Any(show => show is not { TmdbId: > 0 } || show.Season < 0)
                || items.Movies.Any(id => id <= 0))
            {
                return Results.BadRequest(new { error = "Invalid items." });
            }

            PersonalListResult? result = null;
            IResult response = await ImportAsync(async () => result = await context.RequestServices
                .GetRequiredService<PersonalListService>().AddAsync(name, items, cancellationToken));
            return result is null && response is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK }
                ? Results.NotFound(new { error = "There is not exactly one list with this name." })
                : response;
        });

        return endpoints;
    }

    private static async Task<IResult> ImportAsync<T>(Func<Task<T>> import)
    {
        try
        {
            return Results.Ok(await import());
        }
        catch (Exception exception) when (exception is TraktNotConnectedException
            or TraktUnavailableException
            or TraktRateLimitedException
            or TraktPersistenceUnavailableException
            or TraktParseException)
        {
            return ToError(
                StatusCodes.Status503ServiceUnavailable,
                "trakt_unavailable",
                "The request did not finish. It is safe to start it again.");
        }
    }

    private static IResult ToError(int statusCode, string code, string error)
    {
        return Results.Json(new { code, error }, statusCode: statusCode);
    }
}
