using Microsoft.Extensions.Logging;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>Reads which titles have a rating in the connected Trakt account.</summary>
public sealed class TraktRatedTitles(
    ITraktAccessTokenProvider accessTokenProvider,
    TraktTvClient client,
    ILogger<TraktRatedTitles> logger) : IRatedTitlesSource
{
    public async Task<RatedTitles?> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            return new RatedTitles(
                (await client.GetMovieRatingsAsync(accessToken, cancellationToken)).Select(movie => movie.TmdbId).ToHashSet(),
                await client.GetRatedShowsAsync(accessToken, cancellationToken),
                await client.GetRatedSeasonsAsync(accessToken, cancellationToken));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Ratings cannot be read from Trakt ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }
}
