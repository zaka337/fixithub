using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using FixItHub.Application.Models;

namespace FixItHub.Infrastructure.Client.Http;

/// <summary>
/// A <see cref="DelegatingHandler"/> in the HttpClient pipeline of every secured API call:
/// <list type="number">
/// <item>attaches "Authorization: Bearer &lt;access token&gt;";</item>
/// <item>when the API answers 401 (the access token expired), calls POST /api/auth/refresh ONCE, saves the rotated token pair and replays
/// the request ONCE with the new access token;</item>
/// <item>if the refresh is refused, clears the session (both tokens) so the app returns to the login page;</item>
/// <item>never touches the authentication calls themselves (register, login, refresh, logout): they are not retried and carry no token.</item>
/// </list>
/// The refresh call uses a different, handler-free HttpClient; if it went through this pipeline, a failing refresh would trigger another
/// refresh forever. Tokens are never written to logs.
/// </summary>
public sealed class RefreshingBearerHandler : DelegatingHandler
{
    private readonly ITokenStore _tokens;
    private readonly HttpClient _publicClient;

    // Several requests can expire at the same moment; only one refresh runs, the others reuse its result (a refresh token works once).
    // Static: the app has more than one secured HttpClient (reads and the assistant), and they share ONE token pair.
    private static readonly SemaphoreSlim _refreshLock = new(1, 1);

    public RefreshingBearerHandler(ITokenStore tokens, HttpClient publicClient, HttpMessageHandler? innerHandler = null)
    {
        _tokens = tokens;
        _publicClient = publicClient;
        InnerHandler = innerHandler ?? new HttpClientHandler();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsAuthenticationCall(request))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        // A request body can only be sent once, so keep a copy in case the request must be replayed.
        var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var contentType = request.Content?.Headers.ContentType;

        var used = await _tokens.GetAccessTokenAsync();
        if (!string.IsNullOrWhiteSpace(used))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", used);
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response; // includes 403: signed in but not allowed. A refresh would not help.
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var current = await _tokens.GetAccessTokenAsync();
            if (string.Equals(current, used, StringComparison.Ordinal))
            {
                var refresh = await _tokens.GetRefreshTokenAsync();
                if (string.IsNullOrWhiteSpace(refresh))
                {
                    return response; // signed out: nothing to refresh with
                }

                using var renewal = await SendRefreshAsync(refresh, cancellationToken);
                if (renewal is null)
                {
                    return response; // the API could not be reached: keep the session, the caller sees the 401
                }

                if (!renewal.IsSuccessStatusCode)
                {
                    await _tokens.ClearAsync(); // refresh token revoked or expired: the user must log in again
                    return response;
                }

                var renewed = await renewal.Content.ReadFromJsonAsync<TokenResponse>(ApiJson.Options, cancellationToken);
                if (renewed is null)
                {
                    return response;
                }

                await _tokens.SaveAsync(renewed);
                current = renewed.AccessToken;
            }

            if (string.IsNullOrWhiteSpace(current))
            {
                return response;
            }

            response.Dispose();
            using var replay = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers.Where(h => !h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
            {
                replay.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (body is not null)
            {
                replay.Content = new ByteArrayContent(body);
                replay.Content.Headers.ContentType = contentType;
            }

            replay.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current);
            return await base.SendAsync(replay, cancellationToken); // ONE replay only: whatever it returns is the answer
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<HttpResponseMessage?> SendRefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        try
        {
            return await _publicClient.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(refreshToken), ApiJson.Options, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool IsAuthenticationCall(HttpRequestMessage request) =>
        request.RequestUri is { } uri && uri.AbsolutePath.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase)
        && !uri.AbsolutePath.EndsWith("/me", StringComparison.OrdinalIgnoreCase);
}
