namespace FixItHub.Infrastructure;

/// <summary>Accepts the URL forms that cloud hosts supply (postgres://..., redis://...) and converts them to the key/value forms Npgsql and StackExchange.Redis expect. Other values pass through unchanged.</summary>
public static class ConnectionStrings
{
    public static string NormalisePostgres(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);
        var port = uri.Port > 0 ? uri.Port : 5432;
        var user = Uri.UnescapeDataString(userInfo[0]);
        var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
        var database = uri.AbsolutePath.TrimStart('/');
        return $"Host={uri.Host};Port={port};Database={database};Username={user};Password={password};SSL Mode=Require;Trust Server Certificate=true";
    }

    public static string? NormaliseRedis(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !(value.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase)))
        {
            return value;
        }

        var uri = new Uri(value);
        var port = uri.Port > 0 ? uri.Port : 6379;
        var result = $"{uri.Host}:{port}";
        var userInfo = uri.UserInfo.Split(':', 2);
        if (userInfo.Length > 1 && userInfo[1].Length > 0)
        {
            result += $",password={Uri.UnescapeDataString(userInfo[1])}";
        }

        if (uri.Scheme.Equals("rediss", StringComparison.OrdinalIgnoreCase))
        {
            result += ",ssl=true";
        }

        return result;
    }
}
