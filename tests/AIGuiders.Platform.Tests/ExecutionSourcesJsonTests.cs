#nullable enable

using AIGuiders.Platform.Execution.Sources;
using Xunit;

namespace AIGuiders.Platform.Tests;

public sealed class ExecutionSourcesJsonTests
{
    sealed record SampleConfig
    {
        public string? RootDir { get; init; }
        public int MaxItems { get; init; }
    }

    [Fact]
    public void JsonFormatReader_reads_camel_and_snake_case_objects()
    {
        const string camel = """
            // comment allowed
            {
              "rootDir": "docs/adr",
              "maxItems": 7,
            }
            """;

        var parsedCamel = SourceCatalog.FromText(camel, JsonFormatReader<SampleConfig>.CamelCase, "mem:camel").Load();
        Assert.Equal("docs/adr", parsedCamel.RootDir);
        Assert.Equal(7, parsedCamel.MaxItems);

        const string snake = """
            {
              "root_dir": "src",
              "max_items": 3
            }
            """;

        var parsedSnake = SourceCatalog.FromText(snake, JsonFormatReader<SampleConfig>.SnakeCase, "mem:snake").Load();
        Assert.Equal("src", parsedSnake.RootDir);
        Assert.Equal(3, parsedSnake.MaxItems);
    }

    [Fact]
    public void JsonTableFormatReader_reads_nested_objects_and_arrays()
    {
        const string json = """
            {
              "profile_id": "cockpit",
              "bindings": [
                { "host_index": 0, "screen": "primary" },
                { "host_index": 1, "screen": { "kind": "index", "index": 2 } }
              ]
            }
            """;

        var table = SourceCatalog.FromText(json, JsonTableFormatReader.Instance, "mem:table").Load();
        Assert.Equal("cockpit", table["profile_id"]);
        var rows = Assert.IsAssignableFrom<IReadOnlyList<object?>>(table["bindings"]);
        Assert.Equal(2, rows.Count);
        var second = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(rows[1]);
        var screen = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(second["screen"]);
        Assert.Equal("index", screen["kind"]);
        Assert.Equal(2L, screen["index"]);
    }
}
