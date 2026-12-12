#nullable enable

using System.Text.Json;

namespace AIGuiders.Platform.Execution.Sources;

public sealed class JsonFormatReader<T> : IFormatReader<T> where T : class
{
    public JsonFormatReader(string? formatName = null, JsonSerializerOptions? options = null)
    {
        FormatName = formatName ?? "json";
        _options = options;
    }

    public string FormatName { get; }

    readonly JsonSerializerOptions? _options;

    public T Read(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return JsonSerialization.Deserialize<T>(text, _options)
            ?? throw new InvalidOperationException("JSON document deserialized to null.");
    }

    public static JsonFormatReader<T> Default { get; } = new(options: JsonSerialization.Default);

    public static JsonFormatReader<T> CamelCase { get; } = new(options: JsonSerialization.CamelCase);

    public static JsonFormatReader<T> SnakeCase { get; } = new(options: JsonSerialization.SnakeCaseLower);
}

public sealed class JsonTableFormatReader : IFormatReader<IReadOnlyDictionary<string, object?>>
{
    public static JsonTableFormatReader Instance { get; } = new();

    public string FormatName => "json";

    public IReadOnlyDictionary<string, object?> Read(string text) => JsonSerialization.ReadTable(text);
}
