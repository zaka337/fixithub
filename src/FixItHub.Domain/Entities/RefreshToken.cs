namespace FixItHub.Domain.Entities;

/// <summary>
/// A refresh-token record. Only the SHA-256 HASH of the token is stored, never the token itself, so a copy of the database
/// cannot be used to renew anybody's session. A token works once (rotation); using it or logging out revokes it.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = string.Empty;

    public string TokenHash { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }

    public DateTime ExpiresUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }

    public bool IsActive(DateTime nowUtc) => RevokedUtc is null && ExpiresUtc > nowUtc;
}
