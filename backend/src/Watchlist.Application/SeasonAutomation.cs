namespace Watchlist.Application;

/// <param name="SeenSeries">Series that were on the watchlist at any time. They are never picked up again.</param>
/// <param name="Followed">Series added to the watchlist since the automation was turned on.</param>
public sealed record SeasonAutomationState(
    IReadOnlyList<int> SeenSeries,
    IReadOnlyList<FollowedSeries> Followed);

public sealed record FollowedSeries(int TmdbId, DateTimeOffset AddedAt, IReadOnlyList<RequestedSeason> Seasons);

/// <summary>A season that was handled once and is not requested again.</summary>
public sealed record RequestedSeason(int SeasonNumber, DateTimeOffset RequestedAt, SeriesDownloadResult Result);

public interface ISeasonAutomationRepository
{
    /// <summary>Returns null until the automation runs for the first time.</summary>
    Task<SeasonAutomationState?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(SeasonAutomationState state, CancellationToken cancellationToken);
}

public enum SeasonDecision
{
    Download = 0,
    OnStreaming = 1,
    InLibrary = 2,
    AvailabilityUnknown = 3
}

public sealed record PlannedSeason(int TmdbId, string Title, int SeasonNumber, SeasonDecision Decision);
