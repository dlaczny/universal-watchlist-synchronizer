namespace Watchlist.Application;

public sealed record StreamingLinkDto(
    int ProviderId,
    string ProviderName,
    string WebUrl,
    string? AndroidUrl,
    string? AndroidTvUrl);
