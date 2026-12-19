using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using Microsoft.AspNetCore.Components.Authorization;

namespace FixItHub.Presentation.Client.Services;

/// <summary>
/// Tells Blazor who is signed in, so [Authorize], AuthorizeView and the router can decide what to show. The answer is "whoever the stored
/// access token describes". When the tokens change (login, logout, refresh, or a refused refresh that clears the session) the store raises
/// an event and Blazor re-checks, so the screen switches to the login page on its own.
/// An EXPIRED access token still counts as signed in: the refresh token gets a new one on the next API call.
/// These checks only decide what to SHOW; the API enforces every permission.
/// </summary>
public sealed class TokenAuthenticationStateProvider : AuthenticationStateProvider
{
    private readonly ITokenStore _tokens;

    public TokenAuthenticationStateProvider(ITokenStore tokens)
    {
        _tokens = tokens;
        _tokens.Changed += (_, _) => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync() =>
        new(JwtPrincipalFactory.FromAccessToken(await _tokens.GetAccessTokenAsync()));
}
