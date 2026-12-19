using Microsoft.AspNetCore.Identity;

namespace FixItHub.Infrastructure.Identity;

/// <summary>The ASP.NET Core Identity user. The login, the password HASH and the lockout live here; the role is an Identity role.</summary>
public class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
}
