using Watchlist.Domain;

namespace Watchlist.Application;

public interface IStreamingLinkClient
{
    /// <summary>
    /// Gets subscription links for the owned providers of one movie.
    /// Returns <see langword="null"/> when the source could not answer, so callers
    /// keep the links they already have. An empty list means no known links.
    /// </summary>
    Task<IReadOnlyList<StreamingLink>?> GetMovieLinksAsync(
        StreamingLinkRequest request,
        CancellationToken cancellationToken);
}
