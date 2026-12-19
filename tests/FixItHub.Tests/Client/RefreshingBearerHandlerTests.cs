using System.Net;
using System.Net.Http.Json;
using FixItHub.Application.Models;
using FixItHub.Infrastructure.Client.Http;

namespace FixItHub.Tests.Client;

/// <summary>The DelegatingHandler: bearer header, one refresh and one replay on an expired token, clean session when the refresh fails.</summary>
public sealed class RefreshingBearerHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An API whose "protected" route accepts only the access token "fresh".</summary>
    private sealed class FakeApi
    {
        public bool RefreshSucceeds = true;
        public readonly FuncHandler Network;

        public FakeApi() => Network = new FuncHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/auth/refresh")
            {
                return RefreshSucceeds
                    ? Http.Json(HttpStatusCode.OK, Http.Tokens("fresh", "refresh-2"))
                    : Http.Status(HttpStatusCode.Unauthorized);
            }

            if (path == "/api/auth/login")
            {
                return Http.Status(HttpStatusCode.Unauthorized);
            }

            if (path == "/api/forbidden")
            {
                return Http.Status(HttpStatusCode.Forbidden); // signed in, but the role is not allowed
            }

            return request.Headers.Authorization?.Parameter == "fresh"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true }) }
                : Http.Status(HttpStatusCode.Unauthorized);
        });
    }

    private static (HttpClient Client, InMemoryTokenStore Tokens, FakeApi Api) Create(string access = "expired", string? refresh = "refresh-1")
    {
        var api = new FakeApi();
        var tokens = new InMemoryTokenStore { Access = access, Refresh = refresh };
        var publicClient = new HttpClient(api.Network) { BaseAddress = new Uri("http://api.test/") };
        var handler = new RefreshingBearerHandler(tokens, publicClient, api.Network);
        return (new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") }, tokens, api);
    }

    [Fact]
    public async Task ItAttachesTheAccessToken_AsABearerHeader()
    {
        var (client, _, api) = Create(access: "fresh");

        var response = await client.GetAsync("api/requests", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Bearer fresh", api.Network.Requests[0].Authorization);
        Assert.Equal(0, api.Network.CountOf(HttpMethod.Post, "/api/auth/refresh"));
    }

    [Fact]
    public async Task OnAnExpiredToken_ItRefreshesOnce_SavesTheRotatedPair_AndReplaysTheRequestOnce()
    {
        var (client, tokens, api) = Create();

        var response = await client.GetAsync("api/requests", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, api.Network.CountOf(HttpMethod.Post, "/api/auth/refresh"));
        Assert.Equal(2, api.Network.CountOf(HttpMethod.Get, "/api/requests"));   // the first try and ONE replay
        Assert.Equal("fresh", tokens.Access);
        Assert.Equal("refresh-2", tokens.Refresh);                               // the refresh token was rotated
    }

    [Fact]
    public async Task WhenTheRefreshIsRefused_TheSessionIsCleared_SoTheAppReturnsToLogin()
    {
        var (client, tokens, api) = Create();
        api.RefreshSucceeds = false;

        var response = await client.GetAsync("api/requests", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(tokens.Access);
        Assert.Null(tokens.Refresh);
        Assert.Equal(1, api.Network.CountOf(HttpMethod.Get, "/api/requests")); // no replay after a failed refresh
    }

    [Fact]
    public async Task ASignedOutUser_IsNeitherRefreshedNorRetried()
    {
        var (client, tokens, api) = Create(access: "expired", refresh: null);

        var response = await client.GetAsync("api/requests", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, api.Network.CountOf(HttpMethod.Post, "/api/auth/refresh"));
        Assert.Equal("expired", tokens.Access);
    }

    [Fact]
    public async Task AForbiddenAnswer_NeverTriggersARefresh()
    {
        var (client, _, api) = Create(access: "fresh");

        var response = await client.GetAsync("api/forbidden", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, api.Network.CountOf(HttpMethod.Post, "/api/auth/refresh"));
    }

    [Fact]
    public async Task LoginAndRefreshCalls_AreExcluded_NoTokenIsAttached_AndTheyAreNeverRetried()
    {
        var (client, _, api) = Create();

        var login = await client.PostAsJsonAsync("api/auth/login", new LoginRequest("a@b.c", "x"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal(1, api.Network.CountOf(HttpMethod.Post, "/api/auth/login"));      // not retried
        Assert.Equal(0, api.Network.CountOf(HttpMethod.Post, "/api/auth/refresh"));    // and no refresh was started because of it
        Assert.Null(api.Network.Requests[0].Authorization);
    }

    [Fact]
    public async Task ARequestBody_IsReplayedAfterTheRefresh()
    {
        var (client, _, api) = Create();

        await client.PostAsJsonAsync("api/requests", new { title = "Leak" }, Ct);

        var posts = api.Network.Requests.Where(r => r.Method == HttpMethod.Post && r.Path == "/api/requests").ToList();
        Assert.Equal(2, posts.Count);
        Assert.All(posts, p => Assert.Contains("Leak", p.Body, StringComparison.Ordinal));
        Assert.Equal("Bearer fresh", posts[1].Authorization);
    }

    [Fact]
    public async Task SeveralRequestsThatExpireTogether_ShareOneRefresh()
    {
        var (client, _, api) = Create();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.GetAsync("api/requests", Ct)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, api.Network.CountOf(HttpMethod.Post, "/api/auth/refresh")); // a refresh token works once
    }
}
