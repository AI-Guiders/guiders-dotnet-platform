#nullable enable

using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIGuiders.Platform.Execution.Sources;

public static class JsonSerialization
{
    public static JsonSerializerOptions Default { get; } = CreateOptions(namingPolicy: null);

    public static JsonSerializerOptions CamelCase { get; } = CreateOptions(JsonNamingPolicy.CamelCase);

    public static JsonSerializerOptions SnakeCaseLower { get; } = CreateOptions(JsonNamingPolicy.SnakeCaseLower);

    public static T? Deserialize<T>(string text, JsonSerializerOptions? options = null) where T : class =>
        JsonSerializer.Deserialize<T>(text, options ?? Default);

    public static IReadOnlyDictionary<string, object?> ReadTable(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("JSON document root must be an object.");
        }

        return ReadObject(document.RootElement);
    }

    static JsonSerializerOptions CreateOptions(JsonNamingPolicy? namingPolicy) => new()
    {
        PropertyNamingPolicy = namingPolicy,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    static IReadOnlyDictionary<string, object?> ReadObject(JsonElement element)
    {
        var table = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            table[property.Name] = ReadValue(property.Value);
        }

        return table;
    }

    static object? ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ReadObject(element),
        JsonValueKind.Array => element.EnumerateArray().Select(ReadValue).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when element.TryGetInt64(out var i) => i,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => null,
    };
}
