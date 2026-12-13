using AIGuiders.Platform.Modeling.Graphs;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Execution.Graphs.Mermaid;

/// <summary>C#-ergonomic builders for <see cref="MermaidOptions{TId, TNode, TEdge}"/> and <see cref="SvgOptions{TId, TNode, TEdge}"/>.</summary>
public static class GraphProjectionOptionsBuilder
{
    public static MermaidOptions<TId, TNode, TEdge> CreateMermaid<TId, TNode, TEdge>(
        Func<TId, TNode, string> nodeLabel,
        Func<TId, string>? nodeId = null,
        MermaidDirection? direction = null,
        MermaidLayout? layout = null,
        Func<TId, TNode, (string Open, string Close)>? nodeShape = null,
        Func<TId, TNode, string?>? nodeClass = null,
        Func<EdgeBinding<TId, TEdge>, string>? edgeArrow = null,
        Func<EdgeBinding<TId, TEdge>, string?>? edgeLabel = null,
        Func<EdgeBinding<TId, TEdge>, string?>? edgeStyle = null,
        Func<TId, TNode, string?>? subgraph = null,
        IEnumerable<(string ClassName, string Style)>? classDefs = null)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(nodeLabel);

        var effectiveNodeId = nodeId is null
            ? FuncConvert.FromFunc<TId, string>(id => GraphProjection.sanitizeId(id?.ToString() ?? string.Empty))
            : FuncConvert.FromFunc<TId, string>(id => GraphProjection.sanitizeId(nodeId(id)));

        var shapeOpt = nodeShape is null
            ? null
            : FSharpOption<FSharpFunc<TId, FSharpFunc<TNode, Tuple<string, string>>>>.Some(
                FuncConvert.FromFunc<TId, TNode, Tuple<string, string>>((id, n) =>
                {
                    var (open, close) = nodeShape(id, n);
                    return Tuple.Create(open, close);
                }));

        var classOpt = nodeClass is null
            ? null
            : FSharpOption<FSharpFunc<TId, FSharpFunc<TNode, FSharpOption<string>?>>>.Some(
                FuncConvert.FromFunc<TId, TNode, FSharpOption<string>?>((id, n) =>
                    ToOption(nodeClass(id, n))));

        var arrowOpt = edgeArrow is null
            ? null
            : FSharpOption<FSharpFunc<EdgeBinding<TId, TEdge>, string>>.Some(
                FuncConvert.FromFunc<EdgeBinding<TId, TEdge>, string>(edgeArrow));

        var edgeLabelOpt = edgeLabel is null
            ? null
            : FSharpOption<FSharpFunc<EdgeBinding<TId, TEdge>, FSharpOption<string>?>>.Some(
                FuncConvert.FromFunc<EdgeBinding<TId, TEdge>, FSharpOption<string>?>(b =>
                    ToOption(edgeLabel(b))));

        var edgeStyleOpt = edgeStyle is null
            ? null
            : FSharpOption<FSharpFunc<EdgeBinding<TId, TEdge>, FSharpOption<string>?>>.Some(
                FuncConvert.FromFunc<EdgeBinding<TId, TEdge>, FSharpOption<string>?>(b =>
                    ToOption(edgeStyle(b))));

        var subgraphOpt = subgraph is null
            ? null
            : FSharpOption<FSharpFunc<TId, FSharpFunc<TNode, FSharpOption<string>?>>>.Some(
                FuncConvert.FromFunc<TId, TNode, FSharpOption<string>?>((id, n) =>
                    ToOption(subgraph(id, n))));

        var classDefList = classDefs is null
            ? FSharpList<Tuple<string, string>>.Empty
            : ListModule.OfSeq(classDefs.Select(c => Tuple.Create(c.ClassName, c.Style)));

        return new MermaidOptions<TId, TNode, TEdge>(
            direction ?? MermaidDirection.LR,
            layout ?? MermaidLayout.Elk,
            effectiveNodeId,
            FuncConvert.FromFunc<TId, TNode, string>(nodeLabel),
            shapeOpt,
            classOpt,
            arrowOpt,
            edgeLabelOpt,
            edgeStyleOpt,
            subgraphOpt,
            classDefList);
    }

    public static SvgOptions<TId, TNode, TEdge> CreateSvg<TId, TNode, TEdge>(
        Func<TId, string> formatId,
        Func<TId, TNode, string> nodeLabel,
        string? title = null,
        Func<TId, TNode, SvgNodeStyle>? nodeStyle = null,
        Func<EdgeBinding<TId, TEdge>, string?>? edgeLabel = null,
        Func<EdgeBinding<TId, TEdge>, string>? edgeColor = null,
        Func<TId, int>? priority = null,
        double nodeWidth = 172.0,
        double nodeHeight = 36.0,
        string background = "#0b101b")
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(formatId);
        ArgumentNullException.ThrowIfNull(nodeLabel);

        return new SvgOptions<TId, TNode, TEdge>(
            ToOption(title),
            FuncConvert.FromFunc(formatId),
            FuncConvert.FromFunc(nodeLabel),
            nodeStyle is null ? null : FSharpOption<FSharpFunc<TId, FSharpFunc<TNode, SvgNodeStyle>>>.Some(FuncConvert.FromFunc(nodeStyle)),
            edgeLabel is null ? null : FSharpOption<FSharpFunc<EdgeBinding<TId, TEdge>, FSharpOption<string>?>>.Some(
                FuncConvert.FromFunc<EdgeBinding<TId, TEdge>, FSharpOption<string>?>(b => ToOption(edgeLabel(b)))),
            edgeColor is null ? null : FSharpOption<FSharpFunc<EdgeBinding<TId, TEdge>, string>>.Some(FuncConvert.FromFunc(edgeColor)),
            priority is null ? null : FSharpOption<FSharpFunc<TId, int>>.Some(FuncConvert.FromFunc(priority)),
            nodeWidth,
            nodeHeight,
            background);
    }

    private static FSharpOption<string>? ToOption(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : FSharpOption<string>.Some(value);
}
