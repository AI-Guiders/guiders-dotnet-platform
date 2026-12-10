using System.IO.Enumeration;
using System.Reflection;
using System.Runtime.Loader;
using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Extensions;
using ArchUnitNET.Fluent;
using ArchUnitNET.Fluent.Predicates;
using ArchUnitNET.Loader;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

public sealed record ArchitectureEngineOptions(
    IReadOnlyList<string> AssemblyPaths,
    string? Configuration = null,
    string? RepoRoot = null,
    IReadOnlyList<string>? ProjectPaths = null,
    IReadOnlyList<RoslynSourceProject>? InlineProjects = null);

public sealed record ArchCheckResult(
    string RuleId,
    string? From,
    string? To,
    bool Passed,
    bool Skipped,
    string Summary,
    string? DocComment,
    IReadOnlyList<string> Violations);

public sealed record EngineReport(
    string EngineName,
    int LoadedAssemblyCount,
    int LoadedTypeCount,
    IReadOnlyList<ArchCheckResult> Results)
{
    public bool Passed => Results.All(r => r.Passed || r.Skipped);
    public int FailedCount => Results.Count(r => !r.Passed && !r.Skipped);
}

public interface IArchitectureEngine
{
    string Name { get; }
    EngineReport Verify(ArchitectureSpec spec, ArchitectureEngineOptions options);
}

public static class AssemblyDiscovery
{
    public static IReadOnlyList<string> DiscoverFromDirectory(string dir)
    {
        if (!Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Assemblies directory not found: '{dir}'.");

        return Directory.EnumerateFiles(dir, "AIGuiders.*.dll", SearchOption.TopDirectoryOnly)
            .Where(p => !p.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static IReadOnlyList<string> DiscoverFromRepoRoot(string repoRoot, string? preferredConfig = null)
    {
        if (!Directory.Exists(repoRoot))
            throw new DirectoryNotFoundException($"Repository root not found: '{repoRoot}'.");

        var srcRoot = Path.Combine(repoRoot, "src");
        if (!Directory.Exists(srcRoot))
            return DiscoverFromDirectory(repoRoot);

        var configOrder = string.IsNullOrWhiteSpace(preferredConfig)
            ? new[] { "Debug", "Release" }
            : [preferredConfig, string.Equals(preferredConfig, "Release", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Release"];

        var byAssemblyName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var projectDir in Directory.EnumerateDirectories(srcRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var projectName = Path.GetFileName(projectDir);
            if (!File.Exists(Path.Combine(projectDir, projectName + ".csproj")))
                continue;

            string? foundDll = null;

            foreach (var cfg in configOrder)
            {
                var candidate = Path.Combine(projectDir, "bin", cfg, "net11.0", projectName + ".dll");
                if (File.Exists(candidate))
                {
                    foundDll = candidate;
                    break;
                }
            }

            if (foundDll is null)
                continue;

            byAssemblyName[projectName] = foundDll;

            // Include sibling Modeling DLLs copied to output (e.g. from guiders-fsharp) if not already present.
            var binDir = Path.GetDirectoryName(foundDll)!;
            foreach (var siblingDll in Directory.EnumerateFiles(binDir, "AIGuiders.Platform.Modeling.*.dll"))
            {
                var sibName = Path.GetFileNameWithoutExtension(siblingDll);
                byAssemblyName.TryAdd(sibName, siblingDll);
            }
        }

        return byAssemblyName.Values
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

public sealed class ArchUnitNetEngine : IArchitectureEngine
{
    public string Name => "archunitnet";

    public EngineReport Verify(ArchitectureSpec spec, ArchitectureEngineOptions options)
    {
        if (options.AssemblyPaths.Count == 0)
        {
            return new EngineReport(
                Name,
                0,
                0,
                [new ArchCheckResult("discover", null, null, false, false, "No assemblies found to analyze.", null, [])]);
        }

        var searchDirs = options.AssemblyPaths
            .Select(Path.GetDirectoryName)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToArray();

        var alc = new ProbeLoadContext(searchDirs);
        var loaded = new List<System.Reflection.Assembly>();
        var loadErrors = new List<string>();

        foreach (var path in options.AssemblyPaths)
        {
            try
            {
                loaded.Add(alc.LoadFromAssemblyPath(Path.GetFullPath(path)));
            }
            catch (Exception ex)
            {
                loadErrors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        var architecture = new ArchLoader()
            .LoadAssemblies(loaded.ToArray())
            .Build();

        var layersById = spec.Layers.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
        var results = new List<ArchCheckResult>();

        if (loadErrors.Count > 0)
        {
            results.Add(new ArchCheckResult(
                "load-warnings",
                null,
                null,
                true,
                true,
                $"Skipped {loadErrors.Count} assemblies on load.",
                null,
                loadErrors));
        }

        // 1. Explicit forbid rules
        foreach (var forbid in spec.ForbidRules)
        {
            if (!layersById.TryGetValue(forbid.From, out var fromLayer) ||
                !layersById.TryGetValue(forbid.To, out var toLayer))
            {
                results.Add(new ArchCheckResult(
                    $"forbid {forbid.From} -> {forbid.To}",
                    forbid.From,
                    forbid.To,
                    false,
                    false,
                    $"Unknown layer in forbid rule '{forbid.From} -> {forbid.To}'.",
                    forbid.DocComment,
                    []));
                continue;
            }

            results.Add(EvaluateNotDependOn(architecture, fromLayer, toLayer, forbid.DocComment, "forbid"));
        }

        // 2. Strict allow checks across internal layers
        if (spec.StrictAllow)
        {
            var allowSet = spec.AllowRules
                .Select(a => (a.From.ToLowerInvariant(), a.To.ToLowerInvariant()))
                .ToHashSet();
            var internalLayers = spec.Layers
                .Where(l => l.Kind is LayerKind.Assembly or LayerKind.Namespace)
                .ToArray();

            foreach (var fromLayer in internalLayers)
            {
                foreach (var toLayer in internalLayers)
                {
                    if (string.Equals(fromLayer.Id, toLayer.Id, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (allowSet.Contains((fromLayer.Id.ToLowerInvariant(), toLayer.Id.ToLowerInvariant())))
                        continue;

                    results.Add(EvaluateNotDependOn(architecture, fromLayer, toLayer, null, "strict_allow"));
                }
            }
        }

        // 3. Cycle detection across assemblies within declared no_cycles layers
        if (spec.NoCycles.Count > 0)
        {
            results.AddRange(EvaluateAssemblyCycles(architecture, layersById, spec.NoCycles));
        }

        return new EngineReport(Name, loaded.Count, architecture.Types.Count(), results);
    }

    private static ArchCheckResult EvaluateNotDependOn(
        ArchUnitNET.Domain.Architecture architecture,
        LayerDef fromLayer,
        LayerDef toLayer,
        string? docComment,
        string kindLabel)
    {
        var ruleId = $"{kindLabel} {fromLayer.Id} -> {toLayer.Id}";
        var fromProvider = Types().That().FollowCustomPredicate(
            new SimplePredicate<IType>(
                t => MatchesLayer(t, fromLayer),
                $"in layer {fromLayer.Id}"));

        var fromCount = fromProvider.GetObjects(architecture).Count();
        if (fromCount == 0)
        {
            return new ArchCheckResult(
                ruleId,
                fromLayer.Id,
                toLayer.Id,
                true,
                true,
                $"Skipped '{ruleId}': layer '{fromLayer.Id}' matched 0 types in loaded assemblies.",
                docComment,
                []);
        }

        IArchRule rule = Types().That().Are(fromProvider)
            .Should().NotDependOnAnyTypesThat()
            .FollowCustomPredicate(
                new SimplePredicate<IType>(
                    t => MatchesLayer(t, toLayer),
                    $"in target layer {toLayer.Id}"));

        var evals = rule.Evaluate(architecture).ToArray();
        var failed = evals.Where(e => !e.Passed).ToArray();
        if (failed.Length == 0)
        {
            return new ArchCheckResult(
                ruleId,
                fromLayer.Id,
                toLayer.Id,
                true,
                false,
                $"PASS {ruleId} ({fromCount} types checked)",
                docComment,
                []);
        }

        var violations = failed
            .Select(e => e.Description)
            .Distinct(StringComparer.Ordinal)
            .Take(25)
            .ToArray();

        return new ArchCheckResult(
            ruleId,
            fromLayer.Id,
            toLayer.Id,
            false,
            false,
            $"FAIL {ruleId} ({failed.Length} violations)",
            docComment,
            violations);
    }

    private static IEnumerable<ArchCheckResult> EvaluateAssemblyCycles(
        ArchUnitNET.Domain.Architecture architecture,
        IReadOnlyDictionary<string, LayerDef> layersById,
        IReadOnlyList<string> cycleLayerIds)
    {
        var scopedLayers = new List<LayerDef>();
        foreach (var id in cycleLayerIds)
        {
            if (!layersById.TryGetValue(id, out var layer))
            {
                yield return new ArchCheckResult(
                    $"no_cycles {id}",
                    null,
                    null,
                    false,
                    false,
                    $"Unknown layer '{id}' in invariants.no_cycles.",
                    null,
                    []);
                yield break;
            }

            scopedLayers.Add(layer);
        }

        var scopedTypes = architecture.Types
            .Where(t => scopedLayers.Any(l => MatchesLayer(t, l)))
            .ToArray();

        var assemblyNames = scopedTypes
            .Select(t => ShortAssemblyName(t.Assembly?.Name))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var edges = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var asm in assemblyNames)
            edges[asm] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in scopedTypes)
        {
            var fromAsm = ShortAssemblyName(t.Assembly?.Name);
            if (string.IsNullOrWhiteSpace(fromAsm) || !edges.TryGetValue(fromAsm, out var adj))
                continue;

            foreach (var dep in t.Dependencies)
            {
                if (dep.Target is GenericParameter)
                    continue;

                var toAsm = ShortAssemblyName(dep.Target?.Assembly?.Name);
                if (!string.IsNullOrWhiteSpace(toAsm)
                    && !string.Equals(fromAsm, toAsm, StringComparison.OrdinalIgnoreCase)
                    && assemblyNames.Contains(toAsm))
                {
                    adj.Add(toAsm);
                }
            }
        }

        var cycles = FindCycles(edges);
        if (cycles.Count == 0)
        {
            yield return new ArchCheckResult(
                "no_cycles",
                null,
                null,
                true,
                false,
                $"PASS no_cycles ({assemblyNames.Count} assemblies checked)",
                null,
                []);
        }
        else
        {
            yield return new ArchCheckResult(
                "no_cycles",
                null,
                null,
                false,
                false,
                $"FAIL no_cycles ({cycles.Count} cycle(s) found)",
                null,
                cycles);
        }
    }

    internal static List<string> FindCycles(Dictionary<string, HashSet<string>> graph)
    {
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 0=unvisited, 1=visiting, 2=done
        var stack = new List<string>();
        var cycles = new List<string>();

        void Dfs(string node)
        {
            state[node] = 1;
            stack.Add(node);

            if (graph.TryGetValue(node, out var neighbors))
            {
                foreach (var next in neighbors.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    state.TryGetValue(next, out var s);
                    if (s == 1)
                    {
                        var startIdx = stack.FindIndex(x => string.Equals(x, next, StringComparison.OrdinalIgnoreCase));
                        if (startIdx >= 0)
                        {
                            var path = stack.Skip(startIdx).Append(next);
                            cycles.Add(string.Join(" -> ", path));
                        }
                    }
                    else if (s == 0)
                    {
                        Dfs(next);
                    }
                }
            }

            stack.RemoveAt(stack.Count - 1);
            state[node] = 2;
        }

        foreach (var node in graph.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (!state.ContainsKey(node))
                Dfs(node);
        }

        return cycles.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    internal static bool MatchesLayer(IType type, LayerDef layer)
    {
        var asmName = ShortAssemblyName(type.Assembly?.Name);
        var nsName = type.Namespace?.FullName ?? "";
        var fullName = type.FullName ?? "";

        foreach (var pat in layer.Patterns)
        {
            switch (layer.Kind)
            {
                case LayerKind.Assembly:
                    if (!string.IsNullOrEmpty(asmName) && MatchesGlob(pat, asmName))
                        return true;
                    break;
                case LayerKind.Namespace:
                case LayerKind.External:
                    if (!string.IsNullOrEmpty(nsName) && MatchesNamespaceOrGlob(pat, nsName))
                        return true;
                    if (!string.IsNullOrEmpty(asmName) && MatchesGlob(pat, asmName))
                        return true;
                    break;
                case LayerKind.Api:
                    if (!string.IsNullOrEmpty(fullName) && MatchesNamespaceOrGlob(pat, fullName))
                        return true;
                    break;
            }
        }

        return false;
    }

    internal static bool MatchesNamespaceOrGlob(string pattern, string target)
    {
        if (pattern.Contains('*') || pattern.Contains('?'))
            return MatchesGlob(pattern, target);

        return string.Equals(target, pattern, StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(pattern + ".", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesGlob(string pattern, string value) =>
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), value.AsSpan(), ignoreCase: true);

    private static string ShortAssemblyName(string? assemblyFullName)
    {
        if (string.IsNullOrWhiteSpace(assemblyFullName))
            return "";
        var comma = assemblyFullName.IndexOf(',', StringComparison.Ordinal);
        return comma >= 0 ? assemblyFullName[..comma].Trim() : assemblyFullName.Trim();
    }

    private sealed class ProbeLoadContext(IReadOnlyList<string> searchDirs) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly Dictionary<string, string> _byName = BuildLookup(searchDirs);

        private static Dictionary<string, string> BuildLookup(IReadOnlyList<string> dirs)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir))
                    continue;
                foreach (var dll in Directory.EnumerateFiles(dir, "*.dll"))
                {
                    var name = Path.GetFileNameWithoutExtension(dll);
                    map.TryAdd(name, dll);
                }
            }
            return map;
        }

        protected override System.Reflection.Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is not null && _byName.TryGetValue(assemblyName.Name, out var path))
                return LoadFromAssemblyPath(path);
            return null;
        }
    }
}
