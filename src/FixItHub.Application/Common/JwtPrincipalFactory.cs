using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace FixItHub.Application.Common;

/// <summary>
/// Turns the access token (a JWT) into the <see cref="ClaimsPrincipal"/> the screens use to decide what to show.
/// <para>
/// The app only READS the token: it never checks the signature (it has no key, and must not). That is fine because the
/// result is used for display only; every request is validated again by the API, which is what actually protects the data.
/// A JWT is signed, not encrypted, so its payload (id, email, roles) is readable here.
/// </para>
/// </summary>
public static class JwtPrincipalFactory
{
    public const string AuthenticationType = "jwt";

    /// <summary>A principal that is not signed in.</summary>
    public static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());

    /// <summary>The principal for a token, or <see cref="Anonymous"/> when the token is missing or unreadable.</summary>
    public static ClaimsPrincipal FromAccessToken(string? jwt)
    {
        var claims = ReadClaims(jwt);
        if (claims is null || claims.Count == 0)
        {
            return Anonymous();
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AuthenticationType, ClaimTypes.Email, ClaimTypes.Role));
    }

    /// <summary>When the token expires (UTC), or null when it has no readable "exp" claim.</summary>
    public static DateTime? GetExpiryUtc(string? jwt)
    {
        var payload = ReadPayload(jwt);
        return payload is { } root && root.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
            : null;
    }

    private static List<Claim>? ReadClaims(string? jwt)
    {
        if (ReadPayload(jwt) is not { } root || root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var claims = new List<Claim>();
        foreach (var property in root.EnumerateObject())
        {
            var type = Normalise(property.Name);
            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                // Several roles are written as a JSON array.
                claims.AddRange(property.Value.EnumerateArray().Select(item => new Claim(type, item.ToString())));
            }
            else
            {
                claims.Add(new Claim(type, property.Value.ToString()));
            }
        }

        return claims;
    }

    // Tokens from this API already use the long ClaimTypes names; map the short registered names as well.
    private static string Normalise(string name) => name switch
    {
        "role" or "roles" => ClaimTypes.Role,
        "email" => ClaimTypes.Email,
        "sub" or "nameid" => ClaimTypes.NameIdentifier,
        _ => name,
    };

    private static JsonElement? ReadPayload(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt))
        {
            return null;
        }

        var parts = jwt.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            var base64 = parts[1].Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
            return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
