using System.Text;

namespace AIGuiders.Platform.Execution.Architecture.Render;

public sealed class MermaidElkRenderer : IArchitectureSceneRenderer
{
    public RenderFormat Format => RenderFormat.Elk;

    public RenderResult Render(ArchitectureScene scene)
    {
        if (scene.IsAllClear)
            return new RenderResult("elk", "");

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

                case ActualEdgeStatus.Denied:
                    var vLabel = string.IsNullOrEmpty(countLabel) ? "DENIED" : $"DENIED ({countLabel})";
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

        return new RenderResult("elk", sb.ToString());
    }

    internal static string SanitizeId(string raw) =>
        new(raw.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
}
