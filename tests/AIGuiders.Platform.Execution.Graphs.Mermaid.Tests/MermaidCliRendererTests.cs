using System.Text;
using AIGuiders.Platform.Execution.Graphs.Mermaid;
using AIGuiders.Platform.Modeling.Graphs;
using Microsoft.FSharp.Core;
using Xunit;

namespace AIGuiders.Platform.Execution.Graphs.Mermaid.Tests;

public sealed class MermaidCliRendererTests
{
    private sealed record NodeDto(string Id, string Label);
    private sealed record EdgeDto(string From, string To, string Label);

    private static Graph<string, NodeDto, EdgeDto> CreateSampleGraph() =>
        Graph.create(
            FuncConvert.FromFunc<NodeDto, string>(n => n.Id),
            FuncConvert.FromFunc<EdgeDto, Tuple<string, string>>(e => Tuple.Create(e.From, e.To)),
            new[]
            {
                new NodeDto("src", "Source"),
                new NodeDto("tr", "Transform"),
                new NodeDto("slot", "Slot"),
            },
            new[]
            {
                new EdgeDto("src", "tr", "raw"),
                new EdgeDto("tr", "slot", "rows"),
            });

    [Fact]
    public async Task RenderMermaidAsync_invokes_runner_with_expected_args_and_cleans_workdir()
    {
        MermaidProcessInvocation? captured = null;
        var renderer = new MermaidCliRenderer(
            async (inv, ct) =>
            {
                captured = inv;
                var outIdx = inv.Arguments.ToList().IndexOf("-o");
                var outPath = inv.Arguments[outIdx + 1];
                await File.WriteAllTextAsync(outPath, "<svg>ok</svg>", Encoding.UTF8, ct);
                return new MermaidProcessOutput(0, "done", "");
            },
            _ => "C:\\tools\\mmdc.cmd");

        var result = await renderer.RenderMermaidAsync(
            "flowchart LR\n  A --> B",
            MermaidOutputFormat.Svg,
            new MermaidRenderOptions { Background = "transparent", Theme = "dark", Width = 1200 });

        Assert.True(result.Success);
        Assert.Equal("mmdc", result.EngineUsed);
        Assert.Equal("<svg>ok</svg>", result.TextContent);
        Assert.NotNull(captured);
        Assert.Contains("-b", captured!.Arguments);
        Assert.Contains("transparent", captured.Arguments);
        Assert.Contains("-w", captured.Arguments);
        Assert.Contains("1200", captured.Arguments);
        Assert.False(Directory.Exists(captured.WorkingDirectory));
    }

    [Fact]
    public async Task RenderGraphAsync_falls_back_to_builtin_svg_when_mmdc_is_missing()
    {
        var renderer = new MermaidCliRenderer(
            (_, _) => throw new InvalidOperationException("Should not run"),
            _ => null);

        var graph = CreateSampleGraph();
        var mermaidOpts = GraphProjectionOptionsBuilder.CreateMermaid<string, NodeDto, EdgeDto>(
            nodeLabel: (_, n) => n.Label,
            layout: MermaidLayout.Elk,
            edgeLabel: b => b.Edge.Label);

        var svgOpts = GraphProjectionOptionsBuilder.CreateSvg<string, NodeDto, EdgeDto>(
            formatId: id => id,
            nodeLabel: (_, n) => n.Label,
            title: "Sample Graph");

        var result = await renderer.RenderGraphAsync(
            graph,
            mermaidOpts,
            svgOpts,
            MermaidOutputFormat.Svg,
            engine: MermaidRenderEngine.Auto);

        Assert.True(result.Success);
        Assert.Equal("builtin-svg", result.EngineUsed);
        Assert.NotNull(result.TextContent);
        Assert.StartsWith("<svg ", result.TextContent);
        Assert.Contains("Source", result.TextContent);
        Assert.Contains("Transform", result.TextContent);
        Assert.Contains("Slot", result.TextContent);
    }

    [Fact]
    public async Task RenderGraphAsync_strict_MermaidCli_fails_cleanly_when_mmdc_missing()
    {
        var renderer = new MermaidCliRenderer(
            (_, _) => throw new InvalidOperationException("Should not run"),
            _ => null);

        var graph = CreateSampleGraph();
        var mermaidOpts = GraphProjection.defaultMermaidOptions<string, NodeDto, EdgeDto>(
            FuncConvert.FromFunc<string, NodeDto, string>((_, n) => n.Label));

        var result = await renderer.RenderGraphAsync(
            graph,
            mermaidOpts,
            format: MermaidOutputFormat.Png,
            engine: MermaidRenderEngine.MermaidCli);

        Assert.False(result.Success);
        Assert.Contains("mmdc", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
