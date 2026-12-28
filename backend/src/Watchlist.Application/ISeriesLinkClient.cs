using Watchlist.Domain;

namespace Watchlist.Application;

public interface ISeriesLinkClient
{
    /// <summary>
    /// Gets subscription links for one episode of a series, or for the whole series when the
    /// episode is not known. Returns an empty list when there are no links or no answer.
    /// </summary>
    Task<IReadOnlyList<StreamingLink>> GetSeriesLinksAsync(
        StreamingLinkRequest request,
        int? seasonNumber,
        int? episodeNumber,
        CancellationToken cancellationToken);
}
