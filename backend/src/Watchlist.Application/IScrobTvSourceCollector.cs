namespace Watchlist.Application;

public interface IScrobTvSourceCollector
{
    Task<ScrobTvSourceSnapshot> CollectAsync(
        int listId,
        CancellationToken cancellationToken);
}
