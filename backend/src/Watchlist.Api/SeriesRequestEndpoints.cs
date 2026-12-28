using Watchlist.Application;

namespace Watchlist.Api;

public static class SeriesRequestEndpoints
{
    public static IEndpointRouteBuilder MapSeriesRequestEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/requests/series/{tmdbId:int}", async (
            int tmdbId,
            SeriesRequestService requests,
            CancellationToken cancellationToken) =>
        {
            if (tmdbId <= 0)
            {
                return Results.BadRequest(new { error = "Invalid series." });
            }

            SeriesDownloadPreviewResult result = await requests.PreviewAsync(tmdbId, cancellationToken);
            return result.Preview is null
                ? ToResponse(result.Error ?? SeriesDownloadResult.Unavailable)
                : Results.Ok(result.Preview);
        });

        endpoints.MapGet("/api/requests/series/{tmdbId:int}/seasons/{seasonNumber:int}", async (
            int tmdbId,
            int seasonNumber,
            ISeriesDownloadClient downloadClient,
            CancellationToken cancellationToken) =>
            tmdbId > 0 && seasonNumber > 0
                ? Results.Ok(await downloadClient.GetSeasonStatusAsync(tmdbId, seasonNumber, cancellationToken))
                : Results.BadRequest(new { error = "Invalid season." }));

        endpoints.MapPost("/api/requests/series", async (
            SeriesDownloadRequest request,
            SeriesRequestService requests,
            CancellationToken cancellationToken) =>
        {
            return request.TmdbId <= 0 || request.SeasonNumber <= 0
                ? Results.BadRequest(new { error = "Invalid season." })
                : ToResponse(await requests.RequestSeasonAsync(request, cancellationToken));
        });

        return endpoints;
    }

    private static IResult ToResponse(SeriesDownloadResult result)
    {
        return result switch
        {
            SeriesDownloadResult.Added => Results.Ok(new { status = "added" }),
            SeriesDownloadResult.SearchStarted => Results.Ok(new { status = "search_started" }),
            SeriesDownloadResult.AlreadyDownloaded => Results.Ok(new { status = "already_downloaded" }),
            SeriesDownloadResult.NotFound => Results.NotFound(new { status = "not_found" }),
            SeriesDownloadResult.TooFarAhead => Results.Conflict(new { status = "too_far_ahead" }),
            SeriesDownloadResult.NotConfigured => Results.Json(
                new { status = "not_configured" },
                statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Json(
                new { status = "unavailable" },
                statusCode: StatusCodes.Status502BadGateway)
        };
    }
}
