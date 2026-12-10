using System.Text;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

public enum DiagramFormat
{
    Dot,
    Mermaid,
    PlantUml,
}

public static class DiagramRenderEngine
{
    public static string Render(ArchitectureSpec spec, DiagramFormat format, EngineReport? report = null) =>
        format switch
        {
            DiagramFormat.Dot => RenderDot(spec, report),
            DiagramFormat.Mermaid => RenderMermaid(spec, report),
            DiagramFormat.PlantUml => RenderPlantUml(spec, report),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };

    private static HashSet<(string From, string To)> FailedEdges(EngineReport? report)
    {
        var set = new HashSet<(string, string)>();
        if (report is null)
            return set;

        foreach (var r in report.Results)
        {
            if (!r.Passed && r.From is not null && r.To is not null)
                set.Add((r.From.ToLowerInvariant(), r.To.ToLowerInvariant()));
        }

        return set;
    }

    private static string RenderDot(ArchitectureSpec spec, EngineReport? report)
    {
        var failed = FailedEdges(report);
        var sb = new StringBuilder();
        sb.AppendLine($"digraph {SanitizeId(spec.Name)} {{");
        sb.AppendLine("  rankdir=LR;");
        sb.AppendLine("  node [shape=box, style=rounded];");

        foreach (var layer in spec.Layers)
        {
            var shape = layer.Kind is LayerKind.External or LayerKind.Api ? "box, style=dashed" : "box, style=rounded";
            sb.AppendLine($"  {SanitizeId(layer.Id)} [label=\"{layer.Id}\\n({layer.Kind})\", shape={shape}];");
        }

        foreach (var allow in spec.AllowRules)
            sb.AppendLine($"  {SanitizeId(allow.From)} -> {SanitizeId(allow.To)} [color=\"#2e7d32\"];");

        foreach (var forbid in spec.ForbidRules)
        {
            if (failed.Contains((forbid.From.ToLowerInvariant(), forbid.To.ToLowerInvariant())))
                sb.AppendLine($"  {SanitizeId(forbid.From)} -> {SanitizeId(forbid.To)} [label=\"VIOLATION\", color=\"#c62828\", penwidth=2.5];");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string RenderMermaid(ArchitectureSpec spec, EngineReport? report)
    {
        var failed = FailedEdges(report);
        var sb = new StringBuilder();
        sb.AppendLine("flowchart LR");

        foreach (var layer in spec.Layers)
            sb.AppendLine($"  {SanitizeId(layer.Id)}[\"{layer.Id} ({layer.Kind})\"]");

        foreach (var allow in spec.AllowRules)
            sb.AppendLine($"  {SanitizeId(allow.From)} --> {SanitizeId(allow.To)}");

        var idx = 0;
        foreach (var forbid in spec.ForbidRules)
        {
            if (failed.Contains((forbid.From.ToLowerInvariant(), forbid.To.ToLowerInvariant())))
            {
                var edgeIdx = spec.AllowRules.Count + idx;
                sb.AppendLine($"  {SanitizeId(forbid.From)} -. VIOLATION .-> {SanitizeId(forbid.To)}");
                sb.AppendLine($"  linkStyle {edgeIdx} stroke:#c62828,stroke-width:3px;");
                idx++;
            }
        }

        return sb.ToString();
    }

    private static string RenderPlantUml(ArchitectureSpec spec, EngineReport? report)
    {
        var failed = FailedEdges(report);
        var sb = new StringBuilder();
        sb.AppendLine($"@startuml {spec.Name}");

        foreach (var layer in spec.Layers)
        {
            var kw = layer.Kind is LayerKind.External or LayerKind.Api ? "interface" : "component";
            sb.AppendLine($"{kw} \"{layer.Id}\" as {SanitizeId(layer.Id)}");
        }

        foreach (var allow in spec.AllowRules)
            sb.AppendLine($"{SanitizeId(allow.From)} --> {SanitizeId(allow.To)}");

        foreach (var forbid in spec.ForbidRules)
        {
            if (failed.Contains((forbid.From.ToLowerInvariant(), forbid.To.ToLowerInvariant())))
                sb.AppendLine($"{SanitizeId(forbid.From)} ..> {SanitizeId(forbid.To)} #red : VIOLATION");
        }

        sb.AppendLine("@enduml");
        return sb.ToString();
    }

    private static string SanitizeId(string raw) =>
        new(raw.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
}
