namespace Watchlist.Application;

/// <summary>
/// Describes aggregate owned-provider availability across all regular seasons.
/// </summary>
public enum TvAnyRegularSeasonAvailabilityState
{
    Available,
    ConfirmedUnavailable,
    Uncertain
}
