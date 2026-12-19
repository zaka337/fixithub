using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;

namespace FixItHub.Application.Services;

/// <summary>
/// Registration, login, refresh-token rotation and logout. Passwords are checked by ASP.NET Core Identity (through
/// <see cref="IIdentityGateway"/>); this service only decides WHEN tokens are issued, rotated and revoked.
/// </summary>
public sealed class AuthService(
    IIdentityGateway identity,
    IAccessTokenIssuer accessTokens,
    IRefreshTokenRepository refreshTokens,
    IUnitOfWork unitOfWork,
    TimeProvider clock)
{
    /// <summary>A refresh token is valid for 7 days, and only once.</summary>
    public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(7);

    /// <summary>Public registration. The role is always Resident: the request has no role field and the caller cannot choose one.</summary>
    public async Task<Result<CurrentUserDto>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return Result.Failure<CurrentUserDto>(ResultError.Validation("Email and password are required."));
        }

        var created = await identity.CreateResidentAsync(request.Email.Trim(), request.Password, request.DisplayName, cancellationToken);
        return created.IsFailure
            ? Result.Failure<CurrentUserDto>(created.Error)
            : Result.Success(new CurrentUserDto(created.Value.Id, created.Value.Email, created.Value.DisplayName, created.Value.Role));
    }

    public async Task<Result<TokenResponse>> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var user = await identity.CheckCredentialsAsync(request.Email?.Trim() ?? string.Empty, request.Password ?? string.Empty, cancellationToken);
        return user.IsFailure
            ? Result.Failure<TokenResponse>(user.Error)
            : Result.Success(await IssueAsync(user.Value, cancellationToken));
    }

    /// <summary>
    /// Exchanges a refresh token for a NEW pair. The old token is marked used in the same atomic step that checks it, so a token
    /// can be used once; an expired, revoked or already used token is refused.
    /// </summary>
    public async Task<Result<TokenResponse>> RefreshAsync(string? refreshToken, CancellationToken cancellationToken = default)
    {
        var invalid = Result.Failure<TokenResponse>(ResultError.Unauthorized("The refresh token is not valid. Please sign in again."));
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return invalid;
        }

        var userId = await refreshTokens.TryConsumeAsync(TokenHasher.Hash(refreshToken), clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (userId is null)
        {
            return invalid;
        }

        var user = await identity.GetUserAsync(userId, cancellationToken);
        return user is null ? invalid : Result.Success(await IssueAsync(user, cancellationToken));
    }

    /// <summary>Revokes the presented refresh token. Always succeeds from the caller's point of view (logging out twice is fine).</summary>
    public async Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            await refreshTokens.TryConsumeAsync(TokenHasher.Hash(refreshToken), clock.GetUtcNow().UtcDateTime, cancellationToken);
        }
    }

    private async Task<TokenResponse> IssueAsync(UserInfo user, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var refresh = TokenHasher.NewRefreshToken();

        // Only the hash is stored, linked to the user and the expiry.
        await refreshTokens.AddAsync(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = TokenHasher.Hash(refresh),
            CreatedUtc = now,
            ExpiresUtc = now.Add(RefreshTokenLifetime),
        }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var (access, expires) = accessTokens.Create(user);
        return new TokenResponse(access, refresh, expires);
    }
}
