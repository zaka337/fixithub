using System.Security.Cryptography;
using System.Text;
using FixItHub.Domain.Common;

namespace FixItHub.Application.Common;

/// <summary>The signed-in user for the current call, built by the API from the validated JWT. Role checks use it, never client input.</summary>
public sealed record CurrentUser(string UserId, string Email, string Role)
{
    public bool IsCoordinator => Role == Roles.Coordinator;

    public bool IsTechnician => Role == Roles.Technician;

    public bool IsResident => Role == Roles.Resident;
}

/// <summary>Hashing of refresh tokens: only the SHA-256 hash is stored on the server.</summary>
public static class TokenHasher
{
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>A new random refresh token (64 random bytes, base64).</summary>
    public static string NewRefreshToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
}
