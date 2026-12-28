using Watchlist.Application;

namespace Watchlist.Api;

public static class TraktEndpoints
{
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

        return endpoints;
    }

    private static IResult ToError(int statusCode, string code, string error)
    {
        return Results.Json(new { code, error }, statusCode: statusCode);
    }
}
