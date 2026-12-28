using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Watchlist.Application;

namespace Watchlist.Infrastructure;

/// <summary>
/// Performs the Trakt device and refresh-token OAuth exchanges.
/// </summary>
public sealed class TraktOAuthClient(
    IHttpClientFactory httpClientFactory,
    IOptions<TraktOptions> options) : ITraktOAuthClient
{
    public const string HttpClientName = "TraktOAuth";

    private const string UserAgent = "WatchlistApp/1.0 (+https://github.com/dlaczny/universal-watchlist-synchronizer)";

    private string? OptionalClientSecret => string.IsNullOrWhiteSpace(options.Value.ClientSecret)
        ? null
        : options.Value.ClientSecret;

    public async Task<TraktDeviceCode> StartDeviceAsync(CancellationToken cancellationToken)
    {
        using HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        DeviceCodeRequest payload = new(options.Value.ClientId);
        using HttpResponseMessage response = await PostAsync(
            httpClient,
            "/oauth/device/code",
            payload,
            cancellationToken);
        EnsureAvailable(response);
        DeviceCodeResponse result = await ReadJsonAsync<DeviceCodeResponse>(
            response,
            cancellationToken);
        if (string.IsNullOrWhiteSpace(result.DeviceCode)
            || string.IsNullOrWhiteSpace(result.UserCode)
            || string.IsNullOrWhiteSpace(result.VerificationUrl)
            || result.ExpiresIn <= 0
            || result.Interval <= 0)
        {
            throw new TraktParseException();
        }

        return new TraktDeviceCode(
            result.DeviceCode,
            result.UserCode,
            result.VerificationUrl,
            ConvertDuration(result.ExpiresIn),
            ConvertDuration(result.Interval));
    }

    public async Task<TraktTokenGrant?> PollDeviceAsync(
        string deviceCode,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        DeviceTokenRequest payload = new(
            deviceCode,
            options.Value.ClientId,
            OptionalClientSecret);
        using HttpResponseMessage response = await PostAsync(
            httpClient,
            "/oauth/device/token",
            payload,
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return null;
        }

        string? outcomeCode = response.StatusCode switch
        {
            HttpStatusCode.NotFound => "invalid",
            HttpStatusCode.Conflict => "already_used",
            HttpStatusCode.Gone => "expired",
            (HttpStatusCode)418 => "denied",
            HttpStatusCode.TooManyRequests => "slow_down",
            _ => null
        };
        if (outcomeCode is not null)
        {
            throw new TraktDeviceAuthorizationException(outcomeCode);
        }

        EnsureAvailable(response);
        return await ReadGrantAsync(response, cancellationToken);
    }

    public async Task<TraktTokenGrant> RefreshAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        RefreshTokenRequest payload = new(
            refreshToken,
            options.Value.ClientId,
            OptionalClientSecret,
            options.Value.RedirectUri,
            "refresh_token");
        using HttpResponseMessage response = await PostAsync(
            httpClient,
            "/oauth/token",
            payload,
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new TraktRefreshRejectedException();
        }

        EnsureAvailable(response);
        return await ReadGrantAsync(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> PostAsync<TPayload>(
        HttpClient httpClient,
        string path,
        TPayload payload,
        CancellationToken cancellationToken)
    {
        using JsonContent content = JsonContent.Create(payload);
        using HttpRequestMessage request = new(HttpMethod.Post, path)
        {
            Content = content
        };
        request.Headers.Add("trakt-api-version", "2");
        request.Headers.Add("trakt-api-key", options.Value.ClientId);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new TraktUnavailableException();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TraktUnavailableException();
        }
    }

    private static void EnsureAvailable(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new TraktUnavailableException();
        }
    }

    private static async Task<TraktTokenGrant> ReadGrantAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        TokenResponse result = await ReadJsonAsync<TokenResponse>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(result.AccessToken)
            || string.IsNullOrWhiteSpace(result.RefreshToken)
            || result.ExpiresIn <= 0
            || result.CreatedAt <= 0)
        {
            throw new TraktParseException();
        }

        DateTimeOffset createdAt;
        try
        {
            createdAt = DateTimeOffset.FromUnixTimeSeconds(result.CreatedAt);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new TraktParseException();
        }

        return new TraktTokenGrant(
            result.AccessToken,
            result.RefreshToken,
            ConvertDuration(result.ExpiresIn),
            createdAt);
    }

    private static TimeSpan ConvertDuration(long seconds)
    {
        try
        {
            return TimeSpan.FromSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new TraktParseException();
        }
        catch (OverflowException)
        {
            throw new TraktParseException();
        }
    }

    private static async Task<TResponse> ReadJsonAsync<TResponse>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            TResponse? result = await response.Content.ReadFromJsonAsync<TResponse>(
                cancellationToken: cancellationToken);
            return result ?? throw new TraktParseException();
        }
        catch (JsonException)
        {
            throw new TraktParseException();
        }
        catch (NotSupportedException)
        {
            throw new TraktParseException();
        }
    }

    private sealed record DeviceCodeRequest(
        [property: JsonPropertyName("client_id")] string ClientId)
    {
        public override string ToString()
        {
            return "DeviceCodeRequest { Values = [REDACTED] }";
        }
    }

    private sealed record DeviceTokenRequest(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("client_id")] string ClientId,
        [property: JsonPropertyName("client_secret"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClientSecret)
    {
        public override string ToString()
        {
            return "DeviceTokenRequest { Values = [REDACTED] }";
        }
    }

    private sealed record RefreshTokenRequest(
        [property: JsonPropertyName("refresh_token")] string RefreshToken,
        [property: JsonPropertyName("client_id")] string ClientId,
        [property: JsonPropertyName("client_secret"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClientSecret,
        [property: JsonPropertyName("redirect_uri")] string RedirectUri,
        [property: JsonPropertyName("grant_type")] string GrantType)
    {
        public override string ToString()
        {
            return "RefreshTokenRequest { Values = [REDACTED] }";
        }
    }

    private sealed record DeviceCodeResponse(
        [property: JsonPropertyName("device_code")] string? DeviceCode,
        [property: JsonPropertyName("user_code")] string? UserCode,
        [property: JsonPropertyName("verification_url")] string? VerificationUrl,
        [property: JsonPropertyName("expires_in")] long ExpiresIn,
        [property: JsonPropertyName("interval")] long Interval)
    {
        public override string ToString()
        {
            return "DeviceCodeResponse { Values = [REDACTED] }";
        }
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] long ExpiresIn,
        [property: JsonPropertyName("created_at")] long CreatedAt)
    {
        public override string ToString()
        {
            return "TokenResponse { Values = [REDACTED] }";
        }
    }
}
