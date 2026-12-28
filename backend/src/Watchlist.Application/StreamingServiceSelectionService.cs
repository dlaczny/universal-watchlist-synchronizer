namespace Watchlist.Application;

public sealed record StreamingServiceChoiceDto(int ProviderId, string Name, bool Selected);

public sealed record StreamingServiceSelectionRequest(IReadOnlyList<int>? ProviderIds);

/// <summary>
/// Reads and changes the chosen streaming services. The choice decides what the app shows
/// and which movies the Radarr export leaves out.
/// </summary>
public sealed class StreamingServiceSelectionService(
    IStreamingServiceSelectionRepository repository,
    TmdbEnrichmentSettings settings)
{
    public async Task<IReadOnlyList<int>> GetSelectedIdsAsync(CancellationToken cancellationToken)
    {
        return await repository.GetAsync(cancellationToken) ?? settings.OwnedProviderIds;
    }

    public async Task<IReadOnlyList<StreamingServiceChoiceDto>> GetAsync(CancellationToken cancellationToken)
    {
        return ToChoices(await GetSelectedIdsAsync(cancellationToken));
    }

    /// <summary>Returns null when the request names an unknown service.</summary>
    public async Task<IReadOnlyList<StreamingServiceChoiceDto>?> SaveAsync(
        StreamingServiceSelectionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ProviderIds is null
            || request.ProviderIds.Any(providerId => StreamingServices.Find(providerId) is null))
        {
            return null;
        }

        int[] selected = request.ProviderIds.Distinct().ToArray();
        await repository.SaveAsync(selected, cancellationToken);
        return ToChoices(selected);
    }

    private static IReadOnlyList<StreamingServiceChoiceDto> ToChoices(IReadOnlyList<int> selected)
    {
        return StreamingServices.All
            .Select(service => new StreamingServiceChoiceDto(
                service.ProviderId,
                service.Name,
                selected.Contains(service.ProviderId)))
            .ToArray();
    }
}
