#nullable enable

using AIGuiders.Platform.Execution.Sources;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;

namespace AIGuiders.Platform.Execution.Presentation.Binding;

/// <summary>
/// <see cref="ISource{T}"/> factories for <see cref="DisplayBindingProfile"/> (JSON and generic table sources).
/// </summary>
public static class DisplayBindingSources
{
    public static IFormatReader<DisplayBindingBuildResult> JsonReader { get; } = new JsonDisplayBindingReader();

    public static IFormatReader<DisplayBindingProfile> JsonProfileReader { get; } = new JsonDisplayBindingProfileReader();

    public static ISource<DisplayBindingBuildResult> FromJson(string json, string? sourceId = null) =>
        SourceCatalog.FromText(json, JsonReader, sourceId);

    public static ISource<DisplayBindingBuildResult> FromJsonFile(string path, string? sourceId = null) =>
        FileSources.FromFile(path, JsonReader, sourceId);

    public static ISource<DisplayBindingProfile> ProfileFromJson(string json, string? sourceId = null) =>
        SourceCatalog.FromText(json, JsonProfileReader, sourceId);

    public static ISource<DisplayBindingProfile> ProfileFromJsonFile(string path, string? sourceId = null) =>
        FileSources.FromFile(path, JsonProfileReader, sourceId);

    public static ISource<DisplayBindingProfile> RequireProfile(ISource<DisplayBindingBuildResult> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return SourceCatalog.From(
            () =>
            {
                var result = source.Load();
                if (!result.IsSuccess || result.Profile is null)
                {
                    throw new InvalidOperationException(result.Error ?? "Failed to build DisplayBindingProfile.");
                }

                return result.Profile;
            },
            source.SourceId);
    }

    sealed class JsonDisplayBindingReader : IFormatReader<DisplayBindingBuildResult>
    {
        public string FormatName => "json";

        public DisplayBindingBuildResult Read(string text)
        {
            var table = JsonTableFormatReader.Instance.Read(text);
            return DisplayBindingProfileBuilder.TryBuild(table);
        }
    }

    sealed class JsonDisplayBindingProfileReader : IFormatReader<DisplayBindingProfile>
    {
        public string FormatName => "json";

        public DisplayBindingProfile Read(string text)
        {
            var result = JsonReader.Read(text);
            if (!result.IsSuccess || result.Profile is null)
            {
                throw new InvalidOperationException(result.Error ?? "Failed to build DisplayBindingProfile.");
            }

            return result.Profile;
        }
    }
}
