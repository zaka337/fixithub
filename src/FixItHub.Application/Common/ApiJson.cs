using System.Text.Json;
using System.Text.Json.Serialization;

namespace FixItHub.Application.Common;

/// <summary>The JSON settings shared by the API and the client, so both sides read and write the same wire format (camelCase, enums as text).</summary>
public static class ApiJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
