namespace Watchlist.Infrastructure;

public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>Optional. Address that shows a message on the phone. It is a secret.</summary>
    public string WebhookUrl { get; init; } = string.Empty;
}
