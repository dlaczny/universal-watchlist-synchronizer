namespace Watchlist.Application;

public interface IMovieSearchClient
{
    /// <summary>Finds any movie by title, also outside the streaming services. Returns null when it cannot be read.</summary>
    Task<IReadOnlyList<StreamingCatalogMovie>?> SearchAsync(string query, CancellationToken cancellationToken);
}
