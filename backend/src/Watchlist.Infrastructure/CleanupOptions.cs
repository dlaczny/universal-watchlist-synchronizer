namespace Watchlist.Infrastructure;

public sealed class CleanupOptions
{
    public const string SectionName = "Cleanup";

    /// <summary>Schedules and deletes watched titles. Off means that nothing is scheduled or deleted.</summary>
    public bool Enabled { get; init; }
}
