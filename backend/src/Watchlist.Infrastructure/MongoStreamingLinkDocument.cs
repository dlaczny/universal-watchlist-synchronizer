using Watchlist.Domain;

namespace Watchlist.Infrastructure;

public sealed class MongoStreamingLinkDocument
{
    public int ProviderId { get; init; }

    public string ProviderName { get; init; } = string.Empty;

    public string WebUrl { get; init; } = string.Empty;

    public string? AndroidUrl { get; init; }

    public string? AndroidTvUrl { get; init; }

    public StreamingLink ToDomain()
    {
        return new StreamingLink(ProviderId, ProviderName, WebUrl, AndroidUrl, AndroidTvUrl);
    }

    public static MongoStreamingLinkDocument FromDomain(StreamingLink link)
    {
        return new MongoStreamingLinkDocument
        {
            ProviderId = link.ProviderId,
            ProviderName = link.ProviderName,
            WebUrl = link.WebUrl,
            AndroidUrl = link.AndroidUrl,
            AndroidTvUrl = link.AndroidTvUrl
        };
    }
}
