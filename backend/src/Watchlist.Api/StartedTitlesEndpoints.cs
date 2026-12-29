using Watchlist.Application;

namespace Watchlist.Api;

public static class StartedTitlesEndpoints
{
    /// <summary>Movies and episodes that were stopped in the middle in Plex.</summary>
    public static IEndpointRouteBuilder MapStartedTitlesEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/plex/started", async (
            IPlaybackClient playbackClient,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            PlaybackLibrary? library = await playbackClient.GetAsync(cancellationToken);
            return library is null
                ? Results.Json(
                    new { error = "Plex cannot be read now." },
                    statusCode: StatusCodes.Status503ServiceUnavailable)
                : Results.Ok(StartedTitles.Choose(library, timeProvider.GetUtcNow()));
        });
        return endpoints;
    }
}
