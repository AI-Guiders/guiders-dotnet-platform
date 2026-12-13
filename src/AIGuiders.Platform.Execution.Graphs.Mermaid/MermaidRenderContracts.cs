using AIGuiders.Platform.Modeling.Graphs;

namespace AIGuiders.Platform.Execution.Graphs.Mermaid;

public enum MermaidOutputFormat
{
    Svg,
    Png,
    Pdf,
}

public enum MermaidRenderEngine
{
    Auto,
    MermaidCli,
    BuiltinSvg,
}

public sealed record MermaidRenderOptions
{
    public string Background { get; init; } = "transparent";
    public string? Theme { get; init; } = "dark";
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int Scale { get; init; } = 2;
    public int TimeoutSeconds { get; init; } = 30;
    public string? PuppeteerConfigPath { get; init; }
    public string? MmdcPathOverride { get; init; }
}

public sealed record MermaidRenderResult(
    bool Success,
    MermaidOutputFormat Format,
    string EngineUsed,
    byte[] Bytes,
    string? TextContent,
    string? ErrorMessage,
    string? ExecutablePath);

public sealed record MermaidProcessInvocation(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    int TimeoutSeconds);

public sealed record MermaidProcessOutput(
    int ExitCode,
    string StdOut,
    string StdErr);

public delegate Task<MermaidProcessOutput> MermaidProcessRunner(
    MermaidProcessInvocation invocation,
    CancellationToken cancellationToken);

public interface IMermaidGraphRenderer
{
    Task<MermaidRenderResult> RenderMermaidAsync(
        string mermaidSource,
        MermaidOutputFormat format = MermaidOutputFormat.Svg,
        MermaidRenderOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<MermaidRenderResult> RenderGraphAsync<TId, TNode, TEdge>(
        Graph<TId, TNode, TEdge> graph,
        MermaidOptions<TId, TNode, TEdge> mermaidOptions,
        SvgOptions<TId, TNode, TEdge>? svgFallbackOptions = null,
        MermaidOutputFormat format = MermaidOutputFormat.Svg,
        MermaidRenderOptions? renderOptions = null,
        MermaidRenderEngine engine = MermaidRenderEngine.Auto,
        CancellationToken cancellationToken = default)
        where TId : notnull;
}
