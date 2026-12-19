using System.Security.Claims;
using System.Text;
using FixItHub.Application.Abstractions;
using FixItHub.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FixItHub.Infrastructure.Identity;

/// <summary>JWT settings (section "Jwt"). The signing key comes from User Secrets or an environment variable, never from source control.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Key { get; set; } = string.Empty;

    public string Issuer { get; set; } = "FixItHub.Api";

    public string Audience { get; set; } = "FixItHub.Client";

    /// <summary>How long an access token lives. Short on purpose; the refresh token renews it.</summary>
    public int AccessTokenSeconds { get; set; } = 600;
}

/// <summary>ASP.NET Core Identity behind <see cref="IIdentityGateway"/>.</summary>
public sealed class IdentityGateway(UserManager<ApplicationUser> users) : IIdentityGateway
{
    public async Task<Result<UserInfo>> CreateResidentAsync(string email, string password, string? displayName, CancellationToken cancellationToken = default)
    {
        if (await users.FindByEmailAsync(email) is not null)
        {
            return Result.Failure<UserInfo>(ResultError.Conflict("That email address is already registered."));
        }

        var name = string.IsNullOrWhiteSpace(displayName) ? email.Split('@')[0] : displayName.Trim();
        var user = new ApplicationUser { UserName = email, Email = email, DisplayName = name };

        // UserManager hashes the password; the original password is never stored.
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            return Result.Failure<UserInfo>(ResultError.Validation(string.Join(" ", created.Errors.Select(e => e.Description))));
        }

        // Public registration ALWAYS creates a Resident. There is no parameter through which a role could be requested.
        var assigned = await users.AddToRoleAsync(user, Roles.Resident);
        if (!assigned.Succeeded)
        {
            return Result.Failure<UserInfo>(ResultError.Validation("The Resident role could not be assigned."));
        }

        return Result.Success(new UserInfo(user.Id, email, name, Roles.Resident));
    }

    public async Task<Result<UserInfo>> CheckCredentialsAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        var rejected = Result.Failure<UserInfo>(ResultError.Unauthorized("Invalid email or password, or the account is temporarily locked."));

        var user = await users.FindByEmailAsync(email);
        if (user is null || await users.IsLockedOutAsync(user))
        {
            return rejected;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user); // 5 failures lock the account for 5 minutes
            return rejected;
        }

        await users.ResetAccessFailedCountAsync(user);
        return Result.Success(await ToInfoAsync(user));
    }

    public async Task<UserInfo?> GetUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await users.FindByIdAsync(userId);
        return user is null ? null : await ToInfoAsync(user);
    }

    private async Task<UserInfo> ToInfoAsync(ApplicationUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var role = Roles.All.FirstOrDefault(roles.Contains) ?? Roles.Resident;
        return new UserInfo(user.Id, user.Email ?? string.Empty, user.DisplayName, role);
    }
}

/// <summary>Creates the short-lived signed access token (HS256 JWT) with the user's id, e-mail, display name and role.</summary>
public sealed class JwtAccessTokenIssuer(IOptions<JwtOptions> options, TimeProvider clock) : IAccessTokenIssuer
{
    public (string Token, DateTime ExpiresUtc) Create(UserInfo user)
    {
        var settings = options.Value;
        var expires = clock.GetUtcNow().UtcDateTime.AddSeconds(settings.AccessTokenSeconds);

        // A JWT is signed, NOT encrypted: only put things in it that the client may read.
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Name, user.DisplayName),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            ]),
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)), SecurityAlgorithms.HmacSha256),
        };

        return (new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }
}
