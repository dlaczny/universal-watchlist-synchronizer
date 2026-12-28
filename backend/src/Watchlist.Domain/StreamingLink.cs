namespace Watchlist.Domain;

/// <summary>
/// Links that open one title on one owned streaming service.
/// </summary>
/// <param name="AndroidUrl">HTTPS app link for Android phones and tablets.</param>
/// <param name="AndroidTvUrl">HTTPS link or Android <c>intent://</c> URI for the TV app.</param>
public sealed record StreamingLink(
    int ProviderId,
    string ProviderName,
    string WebUrl,
    string? AndroidUrl,
    string? AndroidTvUrl);
