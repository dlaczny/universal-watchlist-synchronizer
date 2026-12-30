using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

public sealed class WebhookPhoneNotifier(
    HttpClient httpClient,
    IOptions<NotificationOptions> options,
    ILogger<WebhookPhoneNotifier> logger) : IPhoneNotifier
{
    public async Task<bool> SendAsync(
        string title,
        string message,
        CancellationToken cancellationToken,
        string? link = null)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PostAsJsonAsync(
                options.Value.WebhookUrl,
                new { title, message, link },
                cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            logger.LogWarning("The phone message was refused ({StatusCode}).", response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
            && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("The phone message was not sent ({ErrorType}).", exception.GetType().Name);
        }

        return false;
    }
}
