using System.Reflection;
using System.Text.Json;

namespace FixItHub.Presentation.Client.Services;

/// <summary>
/// Environment-specific client settings. The environment name (Local, Docker or Azure) selects one embedded file
/// (Config/clientsettings.{name}.json). Switching environment is a setting, never an edit of a Razor component.
/// Order: FIXITHUB_ENVIRONMENT, else Local for Debug builds and Azure for Release builds. FIXITHUB_API_URL overrides the address.
/// </summary>
public sealed record ClientEnvironment(string Name, string ApiBaseUrl, int ReadCacheSeconds)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record Settings(string ApiBaseUrl, string? AndroidApiBaseUrl, int ReadCacheSeconds = 120);

    public static ClientEnvironment Load(bool isAndroid)
    {
        var name = Environment.GetEnvironmentVariable("FIXITHUB_ENVIRONMENT");
        if (string.IsNullOrWhiteSpace(name))
        {
#if DEBUG
            name = "Local";
#else
            name = "Azure";
#endif
        }

        var assembly = typeof(ClientEnvironment).Assembly;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith($"clientsettings.{name}.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Unknown FIXITHUB_ENVIRONMENT '{name}'. Use Local, Docker or Azure.");

        using var stream = assembly.GetManifestResourceStream(resource)!;
        var settings = JsonSerializer.Deserialize<Settings>(stream, JsonOptions)!;

        var url = Environment.GetEnvironmentVariable("FIXITHUB_API_URL")
            ?? (isAndroid && !string.IsNullOrWhiteSpace(settings.AndroidApiBaseUrl) ? settings.AndroidApiBaseUrl : settings.ApiBaseUrl);
        return new ClientEnvironment(name, url, settings.ReadCacheSeconds);
    }
}
