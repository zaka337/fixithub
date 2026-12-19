using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;

namespace FixItHub.Infrastructure.Client.Http;

/// <summary>
/// The one place that sends HTTP calls and turns the outcome into an <see cref="ApiResult"/>. Screens never see an exception for the
/// normal failures: a refused request carries its status and message, and an unreachable API is status 0.
/// </summary>
internal static class ApiCaller
{
    public static async Task<ApiResult<T>> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? body, CancellationToken cancellationToken)
    {
        var (response, failure) = await TrySendAsync(client, method, url, body, cancellationToken);
        if (response is null)
        {
            return new ApiResult<T>(0, failure!, default);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return new ApiResult<T>((int)response.StatusCode, await ReadErrorAsync(response, cancellationToken), default);
            }

            try
            {
                var value = await response.Content.ReadFromJsonAsync<T>(ApiJson.Options, cancellationToken);
                return new ApiResult<T>((int)response.StatusCode, "OK", value);
            }
            catch (JsonException)
            {
                return new ApiResult<T>(0, "The API answered in an unexpected format.", default);
            }
        }
    }

    public static async Task<ApiResult> SendAsync(HttpClient client, HttpMethod method, string url, object? body, CancellationToken cancellationToken)
    {
        var (response, failure) = await TrySendAsync(client, method, url, body, cancellationToken);
        if (response is null)
        {
            return new ApiResult(0, failure!);
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? new ApiResult((int)response.StatusCode, "OK")
                : new ApiResult((int)response.StatusCode, await ReadErrorAsync(response, cancellationToken));
        }
    }

    private static async Task<(HttpResponseMessage? Response, string? Failure)> TrySendAsync(
        HttpClient client, HttpMethod method, string url, object? body, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType(), options: ApiJson.Options);
            }

            return (await client.SendAsync(request, cancellationToken), null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "The API request timed out.");
        }
        catch (HttpRequestException)
        {
            return (null, "Cannot reach the API. Check the connection and that the API is running.");
        }
    }

    // The API answers errors as { "message": "..." }.
    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("message", out var message)
                    && message.ValueKind == JsonValueKind.String)
                {
                    return message.GetString() ?? string.Empty;
                }
            }
        }
        catch (JsonException)
        {
            // not JSON: use the generic text below
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired or you are not signed in. Please sign in again.",
            HttpStatusCode.Forbidden => "You are not allowed to do this.",
            HttpStatusCode.NotFound => "That item was not found.",
            HttpStatusCode.Conflict => "The request conflicts with the current state.",
            _ => $"The API rejected the request ({(int)response.StatusCode}).",
        };
    }
}
