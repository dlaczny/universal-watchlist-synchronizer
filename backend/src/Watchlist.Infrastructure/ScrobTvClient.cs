using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>
/// Reads strict, identity-only source state from Scrob without exposing private diagnostics.
/// </summary>
public sealed class ScrobTvClient(
    IHttpClientFactory httpClientFactory,
    IOptions<ScrobOptions> options) : IScrobTvClient
{
    public const string HttpClientName = "ScrobTv";

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64
    };

    public async Task<ScrobTvSourceFingerprint> GetFingerprintAsync(
        int listId,
        CancellationToken cancellationToken)
    {
        EnsurePositive(listId, nameof(listId));
        ScrobOptions configuredOptions = options.Value;
        EnsureConfiguredListId(listId, configuredOptions);
        using HttpClient httpClient = CreateHttpClient(configuredOptions);

        ScrobListRead list = await ReadListAsync(
            httpClient,
            listId,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
        ScrobHistoryPage history = await ReadHistoryPageAsync(
            httpClient,
            1,
            configuredOptions.HistoryPageSize,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ScrobNextUpShow> nextUp = await ReadNextUpAsync(
            httpClient,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);

        return new ScrobTvSourceFingerprint(
            list.ListId,
            list.UpdatedAt,
            list.ItemCount,
            HashWatchlist(list.Shows),
            history.TotalResults,
            history.Items.FirstOrDefault(),
            HashNextUp(nextUp));
    }

    public async Task<IReadOnlyList<ScrobWatchlistShow>> GetWatchlistAsync(
        int listId,
        CancellationToken cancellationToken)
    {
        EnsurePositive(listId, nameof(listId));
        ScrobOptions configuredOptions = options.Value;
        EnsureConfiguredListId(listId, configuredOptions);
        using HttpClient httpClient = CreateHttpClient(configuredOptions);
        ScrobListRead list = await ReadListAsync(
            httpClient,
            listId,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
        return list.Shows;
    }

    public async Task<ScrobHistoryPage> GetCompletedHistoryPageAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        EnsurePositive(page, nameof(page));
        EnsurePositive(pageSize, nameof(pageSize));
        ScrobOptions configuredOptions = options.Value;
        if (pageSize != configuredOptions.HistoryPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        using HttpClient httpClient = CreateHttpClient(configuredOptions);
        return await ReadHistoryPageAsync(
            httpClient,
            page,
            pageSize,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScrobNextUpShow>> GetNextUpAsync(
        CancellationToken cancellationToken)
    {
        ScrobOptions configuredOptions = options.Value;
        using HttpClient httpClient = CreateHttpClient(configuredOptions);
        return await ReadNextUpAsync(
            httpClient,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ScrobListRead> ReadListAsync(
        HttpClient httpClient,
        int listId,
        ScrobOptions configuredOptions,
        CancellationToken cancellationToken)
    {
        string path = string.Create(
            CultureInfo.InvariantCulture,
            $"/lists/{listId}");
        using JsonDocument document = await GetJsonAsync(
            httpClient,
            path,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
        JsonElement root = RequireObject(document.RootElement);

        int responseListId = ReadRequiredInt32(root, "id");
        if (responseListId != listId)
        {
            throw new ScrobSourceMalformedException();
        }

        string privacyLevel = ReadRequiredString(root, "privacy_level");
        if (!string.Equals(privacyLevel, "private", StringComparison.Ordinal))
        {
            throw new ScrobSourceMalformedException();
        }

        if (TryReadUniqueProperty(root, "is_owner", out JsonElement isOwner)
            && isOwner.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            throw new ScrobSourceMalformedException();
        }

        int itemCount = ReadRequiredInt32(root, "item_count");
        if (itemCount < 0)
        {
            throw new ScrobSourceMalformedException();
        }

        DateTimeOffset updatedAt = ReadRequiredTimestamp(root, "updated_at");
        JsonElement itemsElement = ReadRequiredProperty(root, "items");
        if (itemsElement.ValueKind != JsonValueKind.Array
            || itemsElement.GetArrayLength() != itemCount)
        {
            throw new ScrobSourceMalformedException();
        }

        HashSet<int> showIds = [];
        List<ScrobWatchlistShow> shows = [];
        foreach (JsonElement itemElement in itemsElement.EnumerateArray())
        {
            JsonElement item = RequireObject(itemElement);
            if (TryReadUniqueProperty(item, "list_id", out JsonElement itemListIdElement)
                && (!itemListIdElement.TryGetInt32(out int itemListId)
                    || itemListId != listId))
            {
                throw new ScrobSourceMalformedException();
            }

            JsonElement media = RequireObject(ReadRequiredProperty(item, "media"));
            string mediaType = ReadRequiredString(media, "type");
            if (string.Equals(mediaType, "movie", StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(mediaType, "series", StringComparison.Ordinal))
            {
                throw new ScrobSourceMalformedException();
            }

            int tmdbId = ReadRequiredInt32(media, "tmdb_id");
            if (tmdbId <= 0 || !showIds.Add(tmdbId))
            {
                throw new ScrobSourceMalformedException();
            }

            shows.Add(new ScrobWatchlistShow(tmdbId));
        }

        ScrobWatchlistShow[] orderedShows = shows
            .OrderBy(show => show.TmdbId)
            .ToArray();
        return new ScrobListRead(
            responseListId,
            updatedAt,
            itemCount,
            Array.AsReadOnly(orderedShows));
    }

    private static async Task<ScrobHistoryPage> ReadHistoryPageAsync(
        HttpClient httpClient,
        int page,
        int pageSize,
        ScrobOptions configuredOptions,
        CancellationToken cancellationToken)
    {
        if (page > configuredOptions.MaximumHistoryPages)
        {
            throw new ScrobSourceMalformedException();
        }

        string path = string.Create(
            CultureInfo.InvariantCulture,
            $"/history?page={page}&page_size={pageSize}&type=episode");
        using JsonDocument document = await GetJsonAsync(
            httpClient,
            path,
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
        JsonElement root = RequireObject(document.RootElement);

        int responsePage = ReadRequiredInt32(root, "page");
        int responsePageSize = ReadRequiredInt32(root, "page_size");
        int totalResults = ReadRequiredInt32(root, "total_results");
        int totalPages = ReadRequiredInt32(root, "total_pages");
        if (responsePage != page
            || responsePageSize != pageSize
            || totalResults < 0
            || totalResults > configuredOptions.MaximumHistoryItems
            || totalPages <= 0
            || totalPages > configuredOptions.MaximumHistoryPages
            || responsePage > totalPages)
        {
            throw new ScrobSourceMalformedException();
        }

        int calculatedTotalPages = Math.Max(
            1,
            checked((totalResults + pageSize - 1) / pageSize));
        if (totalPages != calculatedTotalPages)
        {
            throw new ScrobSourceMalformedException();
        }

        JsonElement resultsElement = ReadRequiredProperty(root, "results");
        if (resultsElement.ValueKind != JsonValueKind.Array)
        {
            throw new ScrobSourceMalformedException();
        }

        long offset = (long)(page - 1) * pageSize;
        int expectedItemCount = page < totalPages
            ? pageSize
            : (int)Math.Max(0, totalResults - offset);
        if (resultsElement.GetArrayLength() != expectedItemCount)
        {
            throw new ScrobSourceMalformedException();
        }

        List<ScrobCompletedEpisode> items = [];
        foreach (JsonElement eventElement in resultsElement.EnumerateArray())
        {
            JsonElement historyEvent = RequireObject(eventElement);
            if (ReadRequiredInt32(historyEvent, "id") <= 0
                || !ReadRequiredBoolean(historyEvent, "completed"))
            {
                throw new ScrobSourceMalformedException();
            }

            JsonElement media = RequireObject(ReadRequiredProperty(historyEvent, "media"));
            if (!string.Equals(
                    ReadRequiredString(media, "type"),
                    "episode",
                    StringComparison.Ordinal))
            {
                throw new ScrobSourceMalformedException();
            }

            int tmdbId = ReadRequiredInt32(media, "show_tmdb_id");
            int seasonNumber = ReadRequiredInt32(media, "season_number");
            int episodeNumber = ReadRequiredInt32(media, "episode_number");
            if (tmdbId <= 0 || seasonNumber < 0 || episodeNumber <= 0)
            {
                throw new ScrobSourceMalformedException();
            }

            DateTimeOffset? watchedAt = ReadRequiredNullableTimestamp(
                historyEvent,
                "watched_at");
            items.Add(new ScrobCompletedEpisode(
                tmdbId,
                seasonNumber,
                episodeNumber,
                watchedAt));
        }

        return new ScrobHistoryPage(
            responsePage,
            responsePageSize,
            totalResults,
            totalPages,
            items);
    }

    private static async Task<IReadOnlyList<ScrobNextUpShow>> ReadNextUpAsync(
        HttpClient httpClient,
        ScrobOptions configuredOptions,
        CancellationToken cancellationToken)
    {
        using JsonDocument document = await GetJsonAsync(
            httpClient,
            "/history/next-up?include_hidden=true",
            configuredOptions,
            cancellationToken).ConfigureAwait(false);
        JsonElement root = RequireObject(document.RootElement);
        JsonElement nextUpElement = ReadRequiredProperty(root, "next_up");
        if (nextUpElement.ValueKind != JsonValueKind.Array
            || nextUpElement.GetArrayLength() > configuredOptions.MaximumNextUpItems)
        {
            throw new ScrobSourceMalformedException();
        }

        HashSet<int> showIds = [];
        HashSet<int> episodeIds = [];
        List<ScrobNextUpShow> nextUp = [];
        foreach (JsonElement sourceElement in nextUpElement.EnumerateArray())
        {
            JsonElement source = RequireObject(sourceElement);
            if (!string.Equals(
                    ReadRequiredString(source, "type"),
                    "episode",
                    StringComparison.Ordinal))
            {
                throw new ScrobSourceMalformedException();
            }

            int tmdbId = ReadRequiredInt32(source, "show_tmdb_id");
            int tmdbEpisodeId = ReadRequiredInt32(source, "tmdb_id");
            int seasonNumber = ReadRequiredInt32(source, "season_number");
            int episodeNumber = ReadRequiredInt32(source, "episode_number");
            if (tmdbId <= 0
                || tmdbEpisodeId <= 0
                || seasonNumber <= 0
                || episodeNumber <= 0
                || !showIds.Add(tmdbId)
                || !episodeIds.Add(tmdbEpisodeId))
            {
                throw new ScrobSourceMalformedException();
            }

            if (TryReadUniqueProperty(source, "next_up_hidden", out JsonElement hidden)
                && hidden.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
            {
                throw new ScrobSourceMalformedException();
            }

            nextUp.Add(new ScrobNextUpShow(
                tmdbId,
                tmdbEpisodeId,
                seasonNumber,
                episodeNumber));
        }

        ScrobNextUpShow[] orderedNextUp = nextUp
            .OrderBy(show => show.TmdbId)
            .ToArray();
        return Array.AsReadOnly(orderedNextUp);
    }

    private static async Task<JsonDocument> GetJsonAsync(
        HttpClient httpClient,
        string path,
        ScrobOptions configuredOptions,
        CancellationToken cancellationToken)
    {
        string apiKey = NormalizeCredential(configuredOptions.ApiKey);
        using CancellationTokenSource timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(configuredOptions.HttpTimeout);
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);

        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutSource.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ScrobSourceUnavailableException();
            }

            string? contentType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(contentType, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                throw new ScrobSourceMalformedException();
            }

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength > configuredOptions.MaximumResponseBytes)
            {
                throw new ScrobSourceMalformedException();
            }

            await using Stream contentStream = await response.Content.ReadAsStreamAsync(
                timeoutSource.Token).ConfigureAwait(false);
            using MemoryStream buffer = new();
            byte[] readBuffer = new byte[81_920];
            while (true)
            {
                int bytesRead = await contentStream.ReadAsync(
                    readBuffer.AsMemory(),
                    timeoutSource.Token).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break;
                }

                if (buffer.Length + bytesRead > configuredOptions.MaximumResponseBytes)
                {
                    throw new ScrobSourceMalformedException();
                }

                await buffer.WriteAsync(
                    readBuffer.AsMemory(0, bytesRead),
                    timeoutSource.Token).ConfigureAwait(false);
            }

            buffer.Position = 0;
            return await JsonDocument.ParseAsync(
                buffer,
                JsonOptions,
                timeoutSource.Token).ConfigureAwait(false);
        }
        catch (ScrobSourceException)
        {
            throw;
        }
        catch (JsonException)
        {
            throw new ScrobSourceMalformedException();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new ScrobSourceUnavailableException();
        }
        catch (HttpRequestException)
        {
            throw new ScrobSourceUnavailableException();
        }
        catch (IOException)
        {
            throw new ScrobSourceUnavailableException();
        }
    }

    private HttpClient CreateHttpClient(ScrobOptions configuredOptions)
    {
        if (!Uri.TryCreate(configuredOptions.BaseUrl, UriKind.Absolute, out Uri? baseAddress)
            || configuredOptions.HttpTimeout <= TimeSpan.Zero
            || configuredOptions.HttpTimeout == Timeout.InfiniteTimeSpan
            || configuredOptions.MaximumResponseBytes <= 0)
        {
            throw new ScrobSourceUnavailableException();
        }

        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        httpClient.BaseAddress = baseAddress;
        httpClient.Timeout = configuredOptions.HttpTimeout;
        httpClient.MaxResponseContentBufferSize = configuredOptions.MaximumResponseBytes;
        return httpClient;
    }

    private static string HashWatchlist(IReadOnlyList<ScrobWatchlistShow> shows)
    {
        IEnumerable<string> canonicalRows = shows
            .OrderBy(show => show.TmdbId)
            .Select(show => show.TmdbId.ToString(CultureInfo.InvariantCulture));
        return HashCanonicalRows(canonicalRows);
    }

    private static string HashNextUp(IReadOnlyList<ScrobNextUpShow> shows)
    {
        IEnumerable<string> canonicalRows = shows
            .OrderBy(show => show.TmdbId)
            .ThenBy(show => show.SeasonNumber)
            .ThenBy(show => show.EpisodeNumber)
            .Select(show => string.Create(
                CultureInfo.InvariantCulture,
                $"{show.TmdbId}:{show.TmdbEpisodeId}:{show.SeasonNumber}:{show.EpisodeNumber}"));
        return HashCanonicalRows(canonicalRows);
    }

    private static string HashCanonicalRows(IEnumerable<string> rows)
    {
        string canonical = string.Join('\n', rows);
        byte[] bytes = Encoding.UTF8.GetBytes(canonical);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static JsonElement RequireObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ScrobSourceMalformedException();
        }

        return element;
    }

    private static JsonElement ReadRequiredProperty(JsonElement parent, string name)
    {
        if (!TryReadUniqueProperty(parent, name, out JsonElement value))
        {
            throw new ScrobSourceMalformedException();
        }

        return value;
    }

    private static bool TryReadUniqueProperty(
        JsonElement parent,
        string name,
        out JsonElement value)
    {
        if (parent.ValueKind != JsonValueKind.Object)
        {
            throw new ScrobSourceMalformedException();
        }

        bool found = false;
        value = default;
        foreach (JsonProperty property in parent.EnumerateObject())
        {
            if (!property.NameEquals(name))
            {
                continue;
            }

            if (found)
            {
                throw new ScrobSourceMalformedException();
            }

            found = true;
            value = property.Value;
        }

        return found;
    }

    private static int ReadRequiredInt32(JsonElement parent, string name)
    {
        JsonElement value = ReadRequiredProperty(parent, name);
        if (!value.TryGetInt32(out int result))
        {
            throw new ScrobSourceMalformedException();
        }

        return result;
    }

    private static bool ReadRequiredBoolean(JsonElement parent, string name)
    {
        JsonElement value = ReadRequiredProperty(parent, name);
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ScrobSourceMalformedException()
        };
    }

    private static string ReadRequiredString(JsonElement parent, string name)
    {
        JsonElement value = ReadRequiredProperty(parent, name);
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ScrobSourceMalformedException();
        }

        string? result = value.GetString();
        return string.IsNullOrWhiteSpace(result)
            ? throw new ScrobSourceMalformedException()
            : result;
    }

    private static DateTimeOffset ReadRequiredTimestamp(JsonElement parent, string name)
    {
        DateTimeOffset? value = ReadRequiredNullableTimestamp(parent, name);
        return value ?? throw new ScrobSourceMalformedException();
    }

    private static DateTimeOffset? ReadRequiredNullableTimestamp(
        JsonElement parent,
        string name)
    {
        JsonElement value = ReadRequiredProperty(parent, name);
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(
                value.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces
                    | DateTimeStyles.AssumeUniversal
                    | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset result))
        {
            throw new ScrobSourceMalformedException();
        }

        return result.ToUniversalTime();
    }

    private static string NormalizeCredential(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ScrobSourceUnavailableException();
        }

        return value.Trim();
    }

    private static void EnsurePositive(int value, string parameterName)
    {
        if (value <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }

    private static void EnsureConfiguredListId(int listId, ScrobOptions configuredOptions)
    {
        if (listId != configuredOptions.ListId)
        {
            throw new ScrobSourceSnapshotRejectedException();
        }
    }

    private sealed record ScrobListRead(
        int ListId,
        DateTimeOffset UpdatedAt,
        int ItemCount,
        IReadOnlyList<ScrobWatchlistShow> Shows);
}
