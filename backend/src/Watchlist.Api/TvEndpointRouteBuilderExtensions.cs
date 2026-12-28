using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Api;

/// <summary>
/// Maps TV export and retired integration endpoints.
/// </summary>
public static class TvEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Adds the TV export and exact retired Trakt routes to the endpoint builder.
    /// </summary>
    public static IEndpointRouteBuilder MapTvEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/export/tv/sync-state", async (
            ITvExportService exportService,
            CancellationToken cancellationToken) =>
        {
            WorkerTvSnapshotDto? snapshot = await exportService
                .GetTvSyncSnapshotAsync(cancellationToken);
            return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
        });

        if (endpoints.ServiceProvider.GetRequiredService<IOptions<TraktOptions>>().Value.Enabled)
        {
            return endpoints.MapTraktEndpoints();
        }

        endpoints.MapPost("/api/integrations/trakt/device/start", RetiredTraktIntegration);
        endpoints.MapGet("/api/integrations/trakt/status", RetiredTraktIntegration);
        endpoints.MapDelete("/api/integrations/trakt/connection", RetiredTraktIntegration);

        return endpoints;
    }

    private static IResult RetiredTraktIntegration()
    {
        return Results.Json(
            new
            {
                code = "trakt_integration_retired",
                error = "The Trakt integration is retired."
            },
            statusCode: StatusCodes.Status410Gone);
    }
}
