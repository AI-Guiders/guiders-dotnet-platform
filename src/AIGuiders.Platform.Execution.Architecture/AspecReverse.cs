using System.Text;

namespace AIGuiders.Platform.Execution.Architecture;

public sealed record ReverseProjectItem(
    string Name,
    string RelativePath);

public sealed record ReverseProjectEdge(
    string FromProject,
    string ToProject);

public sealed record AspecGeneratedFile(
    string RelativePath,
    string Content);

public sealed record AspecProjectPlan(
    string ProjectName,
    string RootNamespace,
    IReadOnlyList<AspecGeneratedFile> Files);

public interface IAspecReversePlanner
{
    AspecProjectPlan BuildFromSolution(
        string projectName,
        string rootNamespace,
        IReadOnlyList<ReverseProjectItem> projects,
        IReadOnlyList<ReverseProjectEdge> edges);
}

public sealed class AspecReversePlanner : IAspecReversePlanner
{
    public AspecProjectPlan BuildFromSolution(
        string projectName,
        string rootNamespace,
        IReadOnlyList<ReverseProjectItem> projects,
        IReadOnlyList<ReverseProjectEdge> edges)
    {
        var srcProjects = projects
            .Where(p => IsUnderSourceTree(p.RelativePath))
            .ToArray();
        if (srcProjects.Length == 0)
            srcProjects = projects.ToArray();

        var commonPrefix = DetectCommonNamespacePrefix(srcProjects.Select(p => p.Name));
        var layerByProject = new Dictionary<string, (string Family, LayerId LayerId, string Pattern)>(StringComparer.OrdinalIgnoreCase);

        foreach (var proj in srcProjects)
        {
            var (family, layerId, pattern) = ClassifyProject(proj.Name, commonPrefix);
            layerByProject[proj.Name] = (family, layerId, pattern);
        }

        // Group layers by family -> distinct (LayerId, Patterns)
        var families = layerByProject.Values
            .GroupBy(x => x.Family, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var layerEdges = new HashSet<(LayerId From, LayerId To)>();
        foreach (var edge in edges)
        {
            if (!layerByProject.TryGetValue(edge.FromProject, out var fromInfo)
                || !layerByProject.TryGetValue(edge.ToProject, out var toInfo))
            {
                continue;
            }

            if (!fromInfo.LayerId.Equals(toInfo.LayerId))
                layerEdges.Add((fromInfo.LayerId, toInfo.LayerId));
        }

        var files = new List<AspecGeneratedFile>();
        var safeProjId = SanitizeIdentifier(projectName);

        // 1. <projectName>.asproj
        var projContent = new StringBuilder()
            .AppendLine($"module project {safeProjId}")
            .AppendLine($"namespace {rootNamespace}")
            .AppendLine()
            .AppendLine("source_roots = [ \".\" ]")
            .ToString();
        files.Add(new AspecGeneratedFile($"{safeProjId}.asproj", projContent));

        // 2. layers/<family>.as
        var allLayerIds = new List<LayerId>();
        var importedUnits = new List<string>();

        foreach (var famGroup in families)
        {
            var famSlug = SanitizeIdentifier(famGroup.Key);
            var unitName = $"{safeProjId}.layers.{famSlug}";
            var famNs = $"{rootNamespace}.Layers.{famGroup.Key}";
            importedUnits.Add(famNs);

            var distinctLayers = famGroup
                .GroupBy(x => x.LayerId)
                .OrderBy(g => g.Key.Value, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var sb = new StringBuilder();
            sb.AppendLine($"/// Слой семейства {famGroup.Key} (сгенерировано reverse из решения).");
            sb.AppendLine($"module architecture {unitName}");
            sb.AppendLine($"namespace {famNs}");
            sb.AppendLine();
            sb.AppendLine("layers");
            sb.AppendLine("    with");
            sb.AppendLine("        kind = assembly");
            sb.AppendLine("    end with");
            sb.AppendLine();
            sb.AppendLine("    | id | pattern |");

            foreach (var layerGrp in distinctLayers)
            {
                var lid = layerGrp.Key;
                allLayerIds.Add(lid);
                var patterns = string.Join(", ", layerGrp.Select(x => x.Pattern).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                sb.AppendLine($"    | {lid.Value} | {patterns} |");
            }

            sb.AppendLine("end layers");
            sb.AppendLine();
            sb.AppendLine("end architecture");

            files.Add(new AspecGeneratedFile($"layers/{famSlug}.as", sb.ToString()));
        }

        // 3. boundaries.as (external UI & FS IO boundaries)
        var boundariesUnit = $"{safeProjId}.boundaries";
        var boundariesNs = $"{rootNamespace}.Boundaries";
        importedUnits.Add(boundariesNs);
        var boundariesText = new StringBuilder()
            .AppendLine("/// Внешние границы и запрещённые системные API.")
            .AppendLine($"module architecture {boundariesUnit}")
            .AppendLine($"namespace {boundariesNs}")
            .AppendLine()
            .AppendLine("layers")
            .AppendLine("    | id        | kind     | pattern                                                         |")
            .AppendLine("    | ui_extern | external | Microsoft.AspNetCore.Components.*, Avalonia.*, System.Windows.* |")
            .AppendLine("    | fs_io     | api      | System.IO.File, System.IO.Directory                             |")
            .AppendLine("end layers")
            .AppendLine()
            .AppendLine("end architecture")
            .ToString();
        files.Add(new AspecGeneratedFile("boundaries.as", boundariesText));

        // 4. topology.as (entry unit with imports, actual allow edges and no_cycles)
        var topoSb = new StringBuilder();
        topoSb.AppendLine("/// Топология зависимостей (снята reverse из .slnx).");
        topoSb.AppendLine($"module system {safeProjId}.topology");
        topoSb.AppendLine($"namespace {rootNamespace}");
        topoSb.AppendLine();
        foreach (var impNs in importedUnits)
            topoSb.AppendLine($"import architectures from {impNs}");
        topoSb.AppendLine();

        if (layerEdges.Count > 0)
        {
            topoSb.AppendLine("allow");
            foreach (var (from, to) in layerEdges
                         .OrderBy(e => e.From.Value, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(e => e.To.Value, StringComparer.OrdinalIgnoreCase))
            {
                topoSb.AppendLine($"    {from.Value} -> {to.Value}");
            }
            topoSb.AppendLine("end allow");
            topoSb.AppendLine();
        }

        if (allLayerIds.Count > 0)
        {
            var cycleList = string.Join(", ", allLayerIds.Select(l => l.Value).Distinct(StringComparer.OrdinalIgnoreCase));
            topoSb.AppendLine("invariants");
            topoSb.AppendLine("    default = allow");
            topoSb.AppendLine($"    no_cycles = [{cycleList}]");
            topoSb.AppendLine("end invariants");
            topoSb.AppendLine();
        }

        topoSb.AppendLine("end system");
        files.Add(new AspecGeneratedFile("topology.as", topoSb.ToString()));

        return new AspecProjectPlan(safeProjId, rootNamespace, files);
    }

    private static bool IsUnderSourceTree(string relPath)
    {
        var norm = relPath.Replace('\\', '/').TrimStart('/');
        return norm.StartsWith("src/", StringComparison.OrdinalIgnoreCase);
    }

    private static string DetectCommonNamespacePrefix(IEnumerable<string> names)
    {
        var splitNames = names
            .Select(n => n.Split('.', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 3)
            .ToArray();

        if (splitNames.Length == 0)
            return "";

        var first = splitNames[0];
        var prefixLen = 0;
        for (var i = 0; i < first.Length - 1; i++)
        {
            var seg = first[i];
            if (splitNames.All(parts => parts.Length > i + 1 && string.Equals(parts[i], seg, StringComparison.OrdinalIgnoreCase)))
                prefixLen = i + 1;
            else
                break;
        }

        return prefixLen > 0 ? string.Join('.', first.Take(prefixLen)) + "." : "";
    }

    private static (string Family, LayerId LayerId, string Pattern) ClassifyProject(string projectName, string commonPrefix)
    {
        var trimmed = !string.IsNullOrEmpty(commonPrefix) && projectName.StartsWith(commonPrefix, StringComparison.OrdinalIgnoreCase)
            ? projectName[commonPrefix.Length..]
            : projectName;

        var parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var family = parts.Length > 0 ? parts[0] : trimmed;

        if (parts.Length >= 2)
        {
            var sub = parts[1];
            var layerName = SanitizeIdentifier($"{family}_{sub}");
            var pattern = $"{commonPrefix}{family}.{sub}*";
            return (family, new LayerId(layerName), pattern);
        }

        return (family, new LayerId(SanitizeIdentifier(family)), $"{commonPrefix}{family}*");
    }

    private static string SanitizeIdentifier(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        return new string(chars).ToLowerInvariant();
    }
}
