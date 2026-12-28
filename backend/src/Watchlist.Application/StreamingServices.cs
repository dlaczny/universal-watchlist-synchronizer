namespace Watchlist.Application;

/// <param name="ProviderId">Provider ID that TMDB and JustWatch share.</param>
/// <param name="JustWatchCode">Short name that JustWatch filters by.</param>
public sealed record StreamingService(int ProviderId, string Name, string JustWatchCode);

/// <summary>
/// Subscription services in Poland that the user can choose from.
/// </summary>
public static class StreamingServices
{
    public static IReadOnlyList<StreamingService> All { get; } =
    [
        new(1899, "HBO Max", "mxx"),
        new(119, "Amazon Prime Video", "prv"),
        new(1773, "SkyShowtime", "sst"),
        new(283, "Crunchyroll", "cru"),
        new(8, "Netflix", "nfx"),
        new(337, "Disney+", "dnp"),
        new(350, "Apple TV", "atp"),
        new(2101, "CANAL+", "cpr"),
        new(505, "Player", "plp"),
        new(2363, "Polsat Box Go", "pbg"),
        new(2214, "CDA Premium", "cda"),
        new(11, "MUBI", "mbi")
    ];

    /// <summary>Names of the chosen services that offer a title.</summary>
    public static IReadOnlyList<string> NamesOf(
        IReadOnlyList<int> selection,
        IReadOnlyList<int> offeredProviderIds)
    {
        return All
            .Where(service => selection.Contains(service.ProviderId)
                && offeredProviderIds.Contains(service.ProviderId))
            .Select(service => service.Name)
            .ToArray();
    }

    public static StreamingService? Find(int providerId)
    {
        return All.FirstOrDefault(service => service.ProviderId == providerId);
    }
}
