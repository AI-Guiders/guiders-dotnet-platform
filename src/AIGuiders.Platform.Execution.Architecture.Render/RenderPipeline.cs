using System.Text;

using AIGuiders.Platform.Execution.Architecture;

namespace AIGuiders.Platform.Execution.Architecture.Render;

public sealed record RenderResult(
    string Format,
    string Text);

public interface IArchitectureSceneRenderer
{
    string Format { get; }
    RenderResult Render(ArchitectureScene scene);
}

public sealed class MermaidElkRenderer : IArchitectureSceneRenderer
{
    public string Format => "elk";

    public RenderResult Render(ArchitectureScene scene)
    {
        if (scene.IsAllClear)
            return new RenderResult(Format, "");

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine("config:");
        sb.AppendLine("  layout: elk");
        sb.AppendLine("---");
        sb.AppendLine("flowchart LR");

        var groups = scene.Nodes
            .GroupBy(n => n.Group)
            .ToArray();

        if (groups.Length > 1)
        {
            foreach (var grp in groups)
            {
                var grpId = SanitizeId($"grp_{grp.Key}");
                sb.AppendLine($"  subgraph {grpId}[\"{grp.Key}\"]");
                foreach (var node in grp)
                    sb.AppendLine($"    {SanitizeId(node.Id.Value)}[\"{node.Id.Value} ({node.Kind})\"]");
                sb.AppendLine("  end");
            }
        }
        else
        {
            foreach (var node in scene.Nodes)
                sb.AppendLine($"  {SanitizeId(node.Id.Value)}[\"{node.Id.Value} ({node.Kind})\"]");
        }

        for (var i = 0; i < scene.Edges.Count; i++)
        {
            var edge = scene.Edges[i];
            var from = SanitizeId(edge.From.Value);
            var to = SanitizeId(edge.To.Value);
            var countLabel = edge.ProjectCount > 0 ? $"{edge.ProjectCount} proj" : "";

            switch (edge.Status)
            {
                case ActualEdgeStatus.Allowed:
                    if (string.IsNullOrEmpty(countLabel))
                        sb.AppendLine($"  {from} --> {to}");
                    else
                        sb.AppendLine($"  {from} -->|\"{countLabel}\"| {to}");
                    if (scene.IsActual)
                        sb.AppendLine($"  linkStyle {i} stroke:#2e7d32,stroke-width:2px;");
                    break;

                case ActualEdgeStatus.Forbidden:
                    var vLabel = string.IsNullOrEmpty(countLabel) ? "VIOLATION" : $"VIOLATION ({countLabel})";
                    sb.AppendLine($"  {from} -. \"{vLabel}\" .-> {to}");
                    sb.AppendLine($"  linkStyle {i} stroke:#c62828,stroke-width:3px;");
                    break;

                case ActualEdgeStatus.Undeclared:
                    var uLabel = string.IsNullOrEmpty(countLabel) ? "undeclared" : $"undeclared ({countLabel})";
                    sb.AppendLine($"  {from} -. \"{uLabel}\" .-> {to}");
                    sb.AppendLine($"  linkStyle {i} stroke:#ef6c00,stroke-width:2px;");
                    break;
            }
        }

        return new RenderResult(Format, sb.ToString());
    }

    internal static string SanitizeId(string raw) =>
        new(raw.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
}

public enum BusPort
{
    L,
    R,
    T,
    B,
}

public enum BusNodeKind
{
    Service,
    Junction,
}

public sealed record BusGroup(
    string Id,
    string Title,
    string Icon);

public sealed record BusNode(
    string Id,
    string Label,
    string Icon,
    BusNodeKind Kind,
    string GroupId);

public sealed record BusEdge(
    string FromId,
    BusPort FromPort,
    string ToId,
    BusPort ToPort);

public sealed record BusLayoutGraph(
    IReadOnlyList<BusGroup> Groups,
    IReadOnlyList<BusNode> Nodes,
    IReadOnlyList<BusEdge> Edges);

public sealed class MermaidArchitectureBetaRenderer : IArchitectureSceneRenderer
{
    public string Format => "abeta";

    public RenderResult Render(ArchitectureScene scene)
    {
        if (scene.IsAllClear)
            return new RenderResult(Format, "");

        var busGraph = BuildBusGraph(scene);
        return new RenderResult(Format, PrintBusGraph(busGraph));
    }

    public static BusLayoutGraph BuildBusGraph(ArchitectureScene scene)
    {
        var incomingViolations = new Dictionary<LayerId, int>();
        var incomingEdges = new Dictionary<LayerId, List<SceneEdge>>();
        foreach (var e in scene.Edges)
        {
            if (e.Status == ActualEdgeStatus.Forbidden)
                incomingViolations[e.To] = incomingViolations.TryGetValue(e.To, out var v) ? v + e.ProjectCount : e.ProjectCount;

            if (!incomingEdges.TryGetValue(e.To, out var list))
            {
                list = [];
                incomingEdges[e.To] = list;
            }
            list.Add(e);
        }

        var groups = new List<BusGroup>();
        var nodes = new List<BusNode>();
        var groupIdByLayer = new Dictionary<LayerId, string>();

        foreach (var grp in scene.Nodes.GroupBy(n => n.Group))
        {
            var grpId = MermaidElkRenderer.SanitizeId($"grp_{grp.Key}");
            var grpIcon = grp.Key == SceneGroup.Boundaries ? "internet" : "server";
            groups.Add(new BusGroup(grpId, grp.Key.ToString(), grpIcon));

            foreach (var node in grp)
            {
                groupIdByLayer[node.Id] = grpId;
                var svcId = MermaidElkRenderer.SanitizeId(node.Id.Value);
                var icon = node.Kind switch
                {
                    LayerKind.Api => "database",
                    LayerKind.External => "internet",
                    _ => "server",
                };
                var label = incomingViolations.TryGetValue(node.Id, out var violProj) && violProj > 0
                    ? $"{node.Id.Value} ({violProj} viol)"
                    : node.Id.Value;
                nodes.Add(new BusNode(svcId, label, icon, BusNodeKind.Service, grpId));
            }
        }

        var edges = new List<BusEdge>();
        foreach (var (targetId, edgesToTarget) in incomingEdges.OrderBy(k => k.Key.Value, StringComparer.OrdinalIgnoreCase))
        {
            var targetSvc = MermaidElkRenderer.SanitizeId(targetId.Value);
            var grpId = groupIdByLayer.TryGetValue(targetId, out var g) ? g : groups[0].Id;

            if (edgesToTarget.Count == 1)
            {
                var fromSvc = MermaidElkRenderer.SanitizeId(edgesToTarget[0].From.Value);
                edges.Add(new BusEdge(fromSvc, BusPort.R, targetSvc, BusPort.L));
                continue;
            }

            // First junction accepts 3 inputs (L, T, B); each chained junction accepts 2 more (T, B).
            var k = edgesToTarget.Count;
            var busCount = k <= 3 ? 1 : 1 + ((k - 3 + 1) / 2);
            var busChain = new List<string>(busCount);
            for (var b = 0; b < busCount; b++)
            {
                var jId = $"bus_{targetSvc}_{b}";
                busChain.Add(jId);
                nodes.Add(new BusNode(jId, "", "", BusNodeKind.Junction, grpId));
            }

            for (var b = 0; b < busChain.Count - 1; b++)
                edges.Add(new BusEdge(busChain[b], BusPort.R, busChain[b + 1], BusPort.L));
            edges.Add(new BusEdge(busChain[^1], BusPort.R, targetSvc, BusPort.L));

            BusPort[] firstPorts = [BusPort.L, BusPort.T, BusPort.B];
            BusPort[] tailPorts = [BusPort.T, BusPort.B];
            for (var idx = 0; idx < k; idx++)
            {
                var fromSvc = MermaidElkRenderer.SanitizeId(edgesToTarget[idx].From.Value);
                int busIdx;
                BusPort toPort;
                if (idx < 3)
                {
                    busIdx = 0;
                    toPort = firstPorts[idx];
                }
                else
                {
                    var rem = idx - 3;
                    busIdx = 1 + (rem / 2);
                    toPort = tailPorts[rem % 2];
                }

                var fromPort = toPort switch
                {
                    BusPort.T => BusPort.B,
                    BusPort.B => BusPort.T,
                    _ => BusPort.R,
                };
                edges.Add(new BusEdge(fromSvc, fromPort, busChain[busIdx], toPort));
            }
        }

        return new BusLayoutGraph(groups, nodes, edges);
    }

    public static string PrintBusGraph(BusLayoutGraph graph)
    {
        var sb = new StringBuilder();
        sb.AppendLine("architecture-beta");

        var nodesByGroup = graph.Nodes.ToLookup(n => n.GroupId, StringComparer.Ordinal);
        foreach (var grp in graph.Groups)
        {
            sb.AppendLine($"  group {grp.Id}({grp.Icon})[{grp.Title}]");
            foreach (var svc in nodesByGroup[grp.Id].Where(n => n.Kind == BusNodeKind.Service))
                sb.AppendLine($"    service {svc.Id}({svc.Icon})[{svc.Label}] in {grp.Id}");
        }

        foreach (var j in graph.Nodes.Where(n => n.Kind == BusNodeKind.Junction))
            sb.AppendLine($"  junction {j.Id} in {j.GroupId}");

        foreach (var e in graph.Edges)
            sb.AppendLine($"  {e.FromId}:{e.FromPort} --> {e.ToPort}:{e.ToId}");

        return sb.ToString();
    }
}

public enum RenderFormat
{
    Elk,
    ArchitectureBeta,
}

public static class ArchitectureRenderPipeline
{
    public static RenderFormat ParseFormat(string? format) =>
        (format ?? "elk").Trim().ToLowerInvariant() switch
        {
            "elk" or "mermaid" => RenderFormat.Elk,
            "abeta" or "architecture-beta" => RenderFormat.ArchitectureBeta,
            var other => throw new ArgumentException(
                $"Unknown render format '{other}'. Supported: elk (default) | abeta."),
        };

    public static IArchitectureSceneRenderer Resolve(RenderFormat format) =>
        format switch
        {
            RenderFormat.Elk => new MermaidElkRenderer(),
            RenderFormat.ArchitectureBeta => new MermaidArchitectureBetaRenderer(),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };

    public static RenderResult Render(ArchitectureScene scene, RenderFormat format = RenderFormat.Elk) =>
        Resolve(format).Render(scene);

    public static RenderResult Render(ArchitectureScene scene, string? format) =>
        Resolve(ParseFormat(format)).Render(scene);
}

