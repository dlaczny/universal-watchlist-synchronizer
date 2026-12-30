namespace Watchlist.Application;

/// <param name="Season">Null for the whole series.</param>
public sealed record PersonalListShow(int TmdbId, int? Season = null);

/// <param name="Movies">TMDB IDs.</param>
public sealed record PersonalListItems(IReadOnlyList<PersonalListShow> Shows, IReadOnlyList<int> Movies);

/// <param name="Existing">Items that were on the list before.</param>
/// <param name="UnknownToTrakt">TMDB IDs.</param>
public sealed record PersonalListResult(int Added, int Existing, IReadOnlyList<int> UnknownToTrakt);

public sealed record TraktPersonalList(long TraktId, string Name);

public interface ITraktPersonalListClient
{
    Task<IReadOnlyList<TraktPersonalList>> GetListsAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>Trakt keeps every item once, so the same items can be sent again.</summary>
    Task<PersonalListResult> AddToListAsync(
        string accessToken,
        long listId,
        PersonalListItems items,
        CancellationToken cancellationToken);
}

/// <summary>
/// Adds titles to a personal list of the connected Trakt account. The backend never reads personal lists,
/// so nothing on them is downloaded.
/// </summary>
public sealed class PersonalListService(
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktPersonalListClient listClient)
{
    /// <summary>Returns null when the account has no list, or more than one, with this name.</summary>
    public async Task<PersonalListResult?> AddAsync(
        string name,
        PersonalListItems items,
        CancellationToken cancellationToken)
    {
        string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
        TraktPersonalList[] lists = (await listClient.GetListsAsync(accessToken, cancellationToken))
            .Where(list => string.Equals(list.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return lists.Length == 1
            ? await listClient.AddToListAsync(accessToken, lists[0].TraktId, items, cancellationToken)
            : null;
    }
}
