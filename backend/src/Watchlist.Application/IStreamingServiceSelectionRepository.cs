namespace Watchlist.Application;

/// <summary>
/// Stores which streaming services the user pays for now.
/// </summary>
public interface IStreamingServiceSelectionRepository
{
    /// <summary>Returns null until the user chooses for the first time.</summary>
    Task<IReadOnlyList<int>?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(IReadOnlyList<int> providerIds, CancellationToken cancellationToken);
}
