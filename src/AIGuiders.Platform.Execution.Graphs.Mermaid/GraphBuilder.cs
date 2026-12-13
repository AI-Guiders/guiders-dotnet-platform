using AIGuiders.Platform.Modeling.Graphs;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Execution.Graphs.Mermaid;

/// <summary>C#-ergonomic helpers over <see cref="Graph{TId, TNode, TEdge}"/>, <see cref="GraphTraversal"/>, and <see cref="GraphLayout"/>.</summary>
public static class GraphBuilder
{
    public static Graph<TId, TNode, TEdge> Empty<TId, TNode, TEdge>()
        where TId : notnull =>
        Graph.empty<TId, TNode, TEdge>();

    public static Graph<TId, TNode, TEdge> Create<TId, TNode, TEdge>(
        Func<TNode, TId> nodeId,
        Func<TEdge, (TId From, TId To)> endpoints,
        IEnumerable<TNode> nodes,
        IEnumerable<TEdge> edges)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        return Graph.create(
            FuncConvert.FromFunc(nodeId),
            FuncConvert.FromFunc<TEdge, Tuple<TId, TId>>(edge =>
            {
                var (from, to) = endpoints(edge);
                return Tuple.Create(from, to);
            }),
            nodes,
            edges);
    }

    public static Graph<TId, TNode, TEdge> FilterNodes<TId, TNode, TEdge>(
        Graph<TId, TNode, TEdge> graph,
        Func<TId, TNode, bool> predicate)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(predicate);
        return Graph.filterNodes(FuncConvert.FromFunc(predicate), graph);
    }

    public static Graph<TId, TNode, TEdge> FilterEdges<TId, TNode, TEdge>(
        Graph<TId, TNode, TEdge> graph,
        Func<EdgeBinding<TId, TEdge>, bool> predicate)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(predicate);
        return Graph.filterEdges(FuncConvert.FromFunc(predicate), graph);
    }

    public static IReadOnlyList<TId> TopologicalSort<TId, TNode, TEdge>(Graph<TId, TNode, TEdge> graph)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        var result = GraphTraversal.topologicalSort(graph);
        return result.IsOk ? [.. result.ResultValue] : [.. graph.Nodes.Keys];
    }

    public static IReadOnlyList<GridNode<TId>> PackGrid<TId, TNode, TEdge>(
        Graph<TId, TNode, TEdge> graph,
        Func<TId, string> formatId)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(formatId);
        var options = GraphLayout.defaultGridOptions(FuncConvert.FromFunc(formatId));
        return [.. GraphLayout.packGrid(options, graph).Values];
    }
}
