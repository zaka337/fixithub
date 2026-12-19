using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FixItHub.Tests.Api;

/// <summary>Module 1: Identity registration and login, JWT, refresh-token rotation, logout revocation, and role enforcement.</summary>
public sealed class AuthApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewEmail() => $"user{Guid.NewGuid():N}@fixithub.test";

    [Fact]
    public async Task Registration_CreatesAResident_AndNeverAPrivilegedRole()
    {
        var client = factory.CreateClient();
        var email = NewEmail();

        // Even if a client sends a "role" field, it is ignored: the DTO has none and the account is always a Resident.
        var response = await client.PostAsJsonAsync("api/auth/register", new { email, password = ApiFactory.Password, displayName = "New Person", role = "Coordinator" }, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var signedIn = await factory.SignedInAsync(email);
        var me = await (await signedIn.GetAsync("api/auth/me", Ct)).ReadAsync<CurrentUserDto>();
        Assert.Equal(Roles.Resident, me.Role);
        Assert.Equal("New Person", me.DisplayName);
    }

    [Fact]
    public async Task Registration_RejectsADuplicateEmail_AndAWeakPassword()
    {
        var client = factory.CreateClient();

        var duplicate = await client.PostAsJsonAsync("api/auth/register", new RegisterRequest(Accounts.Ayesha, ApiFactory.Password), Ct);
        var weak = await client.PostAsJsonAsync("api/auth/register", new RegisterRequest(NewEmail(), "weakpass"), Ct);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
    }

    [Fact]
    public async Task Login_ReturnsTokens_ButAWrongPasswordIs401()
    {
        var tokens = await factory.LoginTokensAsync(Accounts.Coordinator);
        Assert.False(string.IsNullOrWhiteSpace(tokens.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(tokens.RefreshToken));

        var wrong = await factory.CreateClient().PostAsJsonAsync("api/auth/login", new LoginRequest(Accounts.Coordinator, "Wrong#Pass1"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoints_WithoutAToken_Are401()
    {
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("api/requests", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("api/dashboard", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("api/categories", Ct)).StatusCode);
    }

    [Fact]
    public async Task AnExpiredAccessToken_Is401()
    {
        var expired = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "x"), new Claim(ClaimTypes.Role, Roles.Coordinator)]),
            Issuer = "FixItHub.Api",
            Audience = "FixItHub.Client",
            NotBefore = DateTime.UtcNow.AddMinutes(-20),
            Expires = DateTime.UtcNow.AddMinutes(-10),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(ApiFactory.JwtKey)), SecurityAlgorithms.HmacSha256),
        });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expired);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/requests", Ct)).StatusCode);
    }

    [Fact]
    public async Task Refresh_RotatesTheToken_SoTheOldOneCannotBeReused()
    {
        var tokens = await factory.LoginTokensAsync(Accounts.Ayesha);
        var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(tokens.RefreshToken), Ct);
        var renewed = await first.ReadAsync<TokenResponse>();
        var reuse = await client.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(tokens.RefreshToken), Ct);
        var second = await client.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(renewed.RefreshToken), Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotEqual(tokens.RefreshToken, renewed.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode); // the old token was used up
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);          // the new one works
    }

    [Fact]
    public async Task Logout_RevokesTheRefreshToken()
    {
        var tokens = await factory.LoginTokensAsync(Accounts.Bilal);
        var client = factory.CreateClient();

        var logout = await client.PostAsJsonAsync("api/auth/logout", new RefreshRequest(tokens.RefreshToken), Ct);
        var refresh = await client.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(tokens.RefreshToken), Ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task AnExpiredRefreshToken_IsRefused()
    {
        var tokens = await factory.LoginTokensAsync(Accounts.Sara);
        await factory.WithDbAsync(async db =>
        {
            await db.RefreshTokens.Where(t => t.TokenHash == TokenHasher.Hash(tokens.RefreshToken))
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.ExpiresUtc, DateTime.UtcNow.AddMinutes(-1)), Ct);
            return 0;
        });

        var refresh = await factory.CreateClient().PostAsJsonAsync("api/auth/refresh", new RefreshRequest(tokens.RefreshToken), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task OnlyTheHashOfARefreshToken_IsStored_LinkedToItsUserAndExpiry()
    {
        var tokens = await factory.LoginTokensAsync(Accounts.Hassan);

        var row = await factory.WithDbAsync(db => db.RefreshTokens.SingleAsync(t => t.TokenHash == TokenHasher.Hash(tokens.RefreshToken), Ct));
        var plainTextStored = await factory.WithDbAsync(db => db.RefreshTokens.AnyAsync(t => t.TokenHash == tokens.RefreshToken, Ct));

        Assert.False(plainTextStored);
        Assert.NotEqual(tokens.RefreshToken, row.TokenHash);
        Assert.False(string.IsNullOrEmpty(row.UserId));
        Assert.True(row.ExpiresUtc > DateTime.UtcNow.AddDays(6));
    }

    [Fact]
    public async Task Roles_AreEnforcedOnTheServer()
    {
        var resident = await factory.SignedInAsync(Accounts.Ayesha);
        var technician = await factory.SignedInAsync(Accounts.Hassan);

        Assert.Equal(HttpStatusCode.Forbidden, (await resident.GetAsync("api/reports", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync("api/reports", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await resident.GetAsync("api/technicians", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await resident.PostJsonAsync("api/categories", new CategoryInput("Nope", "x"))).StatusCode);
    }

    [Fact]
    public async Task TheDashboard_ShowsTheCurrentUserAndRoleScopedCounts()
    {
        var resident = await factory.SignedInAsync(Accounts.Ayesha);
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);

        var mine = await (await resident.GetAsync("api/dashboard", Ct)).ReadAsync<DashboardDto>();
        var all = await (await coordinator.GetAsync("api/dashboard", Ct)).ReadAsync<DashboardDto>();

        Assert.Equal(Roles.Resident, mine.Role);
        Assert.Equal(Accounts.Ayesha, mine.Email);
        Assert.Equal(4, mine.Counts.Sum(c => c.Count));   // Ayesha owns 4 of the 11 seeded requests
        Assert.Equal(Roles.Coordinator, all.Role);
        Assert.Equal(11, all.Counts.Sum(c => c.Count));
    }
}
