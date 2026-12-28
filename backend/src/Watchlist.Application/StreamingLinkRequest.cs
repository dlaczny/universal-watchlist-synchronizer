namespace Watchlist.Application;

public sealed record StreamingLinkRequest(
    int TmdbId,
    IReadOnlyList<string> Titles,
    string Region,
    IReadOnlyList<int> OwnedProviderIds);
