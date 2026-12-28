using Watchlist.Domain;

namespace Watchlist.Application;

public sealed record StreamingLinkDto(
    int ProviderId,
    string ProviderName,
    string WebUrl,
    string? AndroidUrl,
    string? AndroidTvUrl)
{
    public static StreamingLinkDto FromDomain(StreamingLink link)
    {
        return new StreamingLinkDto(
            link.ProviderId,
            StreamingServices.Find(link.ProviderId)?.Name ?? link.ProviderName,
            link.WebUrl,
            link.AndroidUrl,
            link.AndroidTvUrl);
    }
}
