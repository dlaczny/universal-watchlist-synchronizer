using System.Text.Json;

namespace Watchlist.Application;

/// <summary>Reads answers of Trakt as they are, without mapping. It never writes.</summary>
public interface ITraktRawClient
{
    Task<JsonElement> GetAsync(string accessToken, string path, CancellationToken cancellationToken);

    /// <summary>Reads every page. A page that repeats an item fails the whole read.</summary>
    Task<IReadOnlyList<JsonElement>> GetAllAsync(string accessToken, string path, CancellationToken cancellationToken);
}

public sealed record TraktExportedList(JsonElement List, IReadOnlyList<JsonElement> Items);

/// <param name="Data">Raw items of Trakt by section, for example "history/movies".</param>
public sealed record TraktExport(
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyDictionary<string, IReadOnlyList<JsonElement>> Data,
    IReadOnlyList<TraktExportedList> Lists);

/// <summary>
/// Reads everything that the owner entered in the connected Trakt account, for a backup.
/// The result is complete or the export fails.
/// </summary>
public sealed class TraktExportService(
    ITraktAccessTokenProvider accessTokenProvider,
    ITraktRawClient client,
    TimeProvider timeProvider)
{
    private const int MaximumAttempts = 3;

    private static readonly IReadOnlyList<(string Name, string Path)> Sections =
    [
        ("history/movies", "/sync/history/movies"),
        ("history/episodes", "/sync/history/episodes"),
        ("ratings/movies", "/sync/ratings/movies"),
        ("ratings/shows", "/sync/ratings/shows"),
        ("ratings/seasons", "/sync/ratings/seasons"),
        ("ratings/episodes", "/sync/ratings/episodes"),
        ("watchlist/movies", "/sync/watchlist/movies/added/asc"),
        ("watchlist/shows", "/sync/watchlist/shows/added/asc"),
        ("watchlist/seasons", "/sync/watchlist/seasons/added/asc"),
        ("watchlist/episodes", "/sync/watchlist/episodes/added/asc"),
        ("dropped/shows", "/users/hidden/dropped?type=show")
    ];

    public async Task<TraktExport> ExportAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaximumAttempts; attempt++)
        {
            string accessToken = await accessTokenProvider.GetValidAccessTokenAsync(cancellationToken);
            string before = await ReadActivitiesAsync(accessToken, cancellationToken);
            TraktExport export = await ReadAsync(accessToken, cancellationToken);

            // A change during the read could move an item between two pages.
            if (await ReadActivitiesAsync(accessToken, cancellationToken) == before)
            {
                return export;
            }
        }

        throw new TraktUnavailableException();
    }

    private async Task<TraktExport> ReadAsync(string accessToken, CancellationToken cancellationToken)
    {
        SortedDictionary<string, IReadOnlyList<JsonElement>> data = new(StringComparer.Ordinal);
        foreach ((string name, string path) in Sections)
        {
            data[name] = await client.GetAllAsync(accessToken, path, cancellationToken);
        }

        JsonElement lists = await client.GetAsync(accessToken, "/users/me/lists", cancellationToken);
        if (lists.ValueKind != JsonValueKind.Array)
        {
            throw new TraktParseException();
        }

        List<TraktExportedList> exportedLists = [];
        foreach (JsonElement list in lists.EnumerateArray())
        {
            long id = ReadListId(list);
            exportedLists.Add(new TraktExportedList(
                list,
                await client.GetAllAsync(accessToken, $"/users/me/lists/{id}/items", cancellationToken)));
        }

        SortedDictionary<string, int> counts = new(
            data.ToDictionary(section => section.Key, section => section.Value.Count),
            StringComparer.Ordinal)
        {
            ["lists"] = exportedLists.Count,
            ["lists/items"] = exportedLists.Sum(list => list.Items.Count)
        };
        return new TraktExport(1, timeProvider.GetUtcNow(), counts, data, exportedLists);
    }

    private async Task<string> ReadActivitiesAsync(string accessToken, CancellationToken cancellationToken)
    {
        return (await client.GetAsync(accessToken, "/sync/last_activities", cancellationToken)).GetRawText();
    }

    private static long ReadListId(JsonElement list)
    {
        return list.ValueKind == JsonValueKind.Object
            && list.TryGetProperty("ids", out JsonElement ids)
            && ids.ValueKind == JsonValueKind.Object
            && ids.TryGetProperty("trakt", out JsonElement trakt)
            && trakt.TryGetInt64(out long id)
            && id > 0
                ? id
                : throw new TraktParseException();
    }
}
