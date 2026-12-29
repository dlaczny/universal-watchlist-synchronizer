using Watchlist.Application;

namespace Watchlist.Api;

/// <summary>Titles watched in streaming apps. A trial: they are listed, and nothing is saved to Trakt.</summary>
public static class VodPlayEndpoints
{
    private const int MaximumTextLength = 500;
    private const int MaximumSeconds = 24 * 60 * 60;
    private const int RecentPlays = 100;

    public static IEndpointRouteBuilder MapVodPlayEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/vod/plays", async (
            VodPlayReport report,
            VodPlayRecognizer recognizer,
            IVodPlayRepository repository,
            CancellationToken cancellationToken) =>
        {
            if (!IsValid(report))
            {
                return Results.BadRequest(new { error = "Invalid play." });
            }

            try
            {
                VodPlay? play = await repository.GetAsync(report.Id, cancellationToken);
                if (play is null)
                {
                    play = await recognizer.RecognizeAsync(report, cancellationToken);
                    await repository.SaveAsync(play, cancellationToken);
                }

                return Results.Ok(ToDto(play));
            }
            catch (VodCatalogUnavailableException)
            {
                // The device sends the play again later.
                return Results.Json(
                    new { error = "Titles cannot be read now." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });
        endpoints.MapGet("/api/vod/plays", async (IVodPlayRepository repository, CancellationToken cancellationToken) =>
            Results.Ok((await repository.GetRecentAsync(RecentPlays, cancellationToken)).Select(ToDto)));
        return endpoints;
    }

    private static bool IsValid(VodPlayReport report)
    {
        return report.Id != Guid.Empty
            && report.App is not null
            && VodPlayRecognizer.Apps.Contains(report.App)
            && new[] { report.Title, report.DisplayTitle, report.DisplaySubtitle, report.MediaId, report.Date }
                .All(text => text is null || text.Length <= MaximumTextLength)
            && report.DurationSeconds is null or (> 0 and <= MaximumSeconds)
            && report.PositionSeconds is >= 0 and <= MaximumSeconds
            && report.PlayedSeconds is >= 0 and <= MaximumSeconds;
    }

    private static object ToDto(VodPlay play)
    {
        return new
        {
            play.Report.Id,
            play.Report.App,
            // What the app said, for titles that were not recognized.
            reported = string.Join(" · ", new[] { play.Report.Title, play.Report.DisplayTitle, play.Report.DisplaySubtitle }
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct()),
            play.Report.WatchedAt,
            play.Report.DurationSeconds,
            play.Report.PositionSeconds,
            play.Report.PlayedSeconds,
            status = play.Status.ToString().ToLowerInvariant(),
            play.Matches
        };
    }
}
