using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FixItHub.Tests.Client;

/// <summary>A fake network layer: every request goes to the supplied function and is recorded.</summary>
internal sealed class FuncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly List<(HttpMethod Method, string Path, string? Authorization, string? Body)> _requests = [];
    private readonly object _gate = new();

    public FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : this(request => Task.FromResult(respond(request)))
    {
    }

    public IReadOnlyList<(HttpMethod Method, string Path, string? Authorization, string? Body)> Requests
    {
        get { lock (_gate) { return [.. _requests]; } }
    }

    public int CountOf(HttpMethod method, string path) => Requests.Count(r => r.Method == method && r.Path == path);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate)
        {
            _requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
        }

        return await respond(request);
    }
}

/// <summary>An <see cref="ITokenStore"/> in memory, standing in for the device's SecureStorage.</summary>
internal sealed class InMemoryTokenStore : ITokenStore
{
    public event EventHandler? Changed;

    public string? Access { get; set; }

    public string? Refresh { get; set; }

    public int SaveCount { get; private set; }

    public Task<string?> GetAccessTokenAsync() => Task.FromResult(Access);

    public Task<string?> GetRefreshTokenAsync() => Task.FromResult(Refresh);

    public Task SaveAsync(TokenResponse tokens)
    {
        SaveCount++;
        Access = tokens.AccessToken;
        Refresh = tokens.RefreshToken;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task ClearAsync()
    {
        Access = null;
        Refresh = null;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

/// <summary>A session provider the test controls: "who is signed in on this device".</summary>
internal sealed class FakeSession : ISessionProvider
{
    public CurrentUserDto? User { get; set; }

    public Task<CurrentUserDto?> GetCurrentUserAsync() => Task.FromResult(User);

    public static CurrentUserDto Resident(string id, string name) => new(id, $"{id}@fixithub.test", name, "Resident");

    public static CurrentUserDto Technician(string id, string name) => new(id, $"{id}@fixithub.test", name, "Technician");
}

internal static class Http
{
    public static HttpResponseMessage Json<T>(HttpStatusCode status, T body) =>
        new(status) { Content = JsonContent.Create(body, options: ApiJson.Options) };

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    public static TokenResponse Tokens(string access, string refresh) => new(access, refresh, DateTime.UtcNow.AddMinutes(2));

    /// <summary>A real JWT signed with a throw-away key (the app only reads it: id, email, name, role).</summary>
    public static string Jwt(string userId, string role, string name = "Test User", TimeSpan? lifetime = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Email, $"{userId}@fixithub.test"),
                new Claim(ClaimTypes.Name, name),
                new Claim(ClaimTypes.Role, role),
            ]),
            Expires = DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromMinutes(5)),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes("client-test-key-0123456789-0123456789")), SecurityAlgorithms.HmacSha256),
        });
}
