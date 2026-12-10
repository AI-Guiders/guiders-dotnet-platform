using System.IO.Enumeration;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.Notations.Bracket;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Execution.Architecture;

public enum ActualEdgeStatus
{
    Allowed,
    Forbidden,
    Undeclared,
}

public enum SceneGroup
{
    Platform,
    Boundaries,
}

public sealed record ViolationWitness(
    string ProjectName,
    string TargetSymbol,
    RelationSpec? CodeEditAnchor = null,
    string? FallbackLocation = null)
{
    public string FormatAnchor()
    {
        if (CodeEditAnchor is RelationSpec.CodeEdit { target: CodeTarget.Symbol sym }
            && sym.doc is DocumentRef.File file)
        {
            var textHint = CodeEditWireEncoding.tryDecodeText(sym.symbol.Container);
            var textVal = textHint is not null && FSharpOption<string>.get_IsSome(textHint) ? textHint.Value : null;
            var member = sym.symbol.Name;
            var hasMember = !string.IsNullOrWhiteSpace(member);
            var hasText = !string.IsNullOrWhiteSpace(textVal);

            if (hasMember && hasText)
                return $"[Kind:CodeEdit; File:{file.Item.Value}; Member:{member}; Text:{textVal}]";
            if (hasMember)
                return $"[Kind:CodeEdit; File:{file.Item.Value}; Member:{member}]";
            if (hasText)
                return $"[Kind:CodeEdit; File:{file.Item.Value}; Text:{textVal}]";
            return $"[Kind:CodeEdit; File:{file.Item.Value}]";
        }

        return FallbackLocation ?? ProjectName;
    }

    public string Format() => $"{FormatAnchor()} -> {TargetSymbol}";
}

public sealed record ArchitectureEngineOptions(
    IReadOnlyList<string> AssemblyPaths,
    string? Configuration = null,
    string? RepoRoot = null,
    IReadOnlyList<string>? ProjectPaths = null,
    string? SolutionPath = null,
    (LayerId From, LayerId To)? FocusEdge = null,
    bool AllAnchors = false);

public sealed record ArchCheckResult(
    string RuleId,
    LayerId? From,
    LayerId? To,
    bool Passed,
    bool Skipped,
    string Summary,
    string? DocComment,
    IReadOnlyList<ViolationWitness> Violations);

public sealed record EngineReport(
    string EngineName,
    int LoadedAssemblyCount,
    int LoadedTypeCount,
    IReadOnlyList<ArchCheckResult> Results)
{
    public bool Passed => Results.All(r => r.Passed || r.Skipped);
    public int FailedCount => Results.Count(r => !r.Passed && !r.Skipped);
}

public sealed record ActualLayerEdge(
    LayerId From,
    LayerId To,
    ActualEdgeStatus Status,
    IReadOnlyList<string> Projects)
{
    public int ProjectCount => Projects.Count;
}

public interface IArchitectureEngine
{
    string Name { get; }
    bool RequiresCompiledAssemblies => false;
    EngineReport Verify(ArchitectureSpec spec, ArchitectureEngineOptions options);
    IReadOnlyList<ActualLayerEdge> DiscoverActualEdges(ArchitectureSpec spec, ArchitectureEngineOptions options);
}

public sealed record SceneNode(
    LayerId Id,
    LayerKind Kind,
    SceneGroup Group);

public sealed record SceneEdge(
    LayerId From,
    LayerId To,
    ActualEdgeStatus Status,
    IReadOnlyList<string> Projects)
{
    public int ProjectCount => Projects.Count;
}

public sealed record ArchitectureScene(
    string Title,
    bool IsActual,
    bool DarkCockpit,
    IReadOnlyList<SceneNode> Nodes,
    IReadOnlyList<SceneEdge> Edges)
{
    public bool IsAllClear => DarkCockpit && IsActual && Edges.Count == 0;
}

public sealed record ArchitectureKernelRequest(
    IReadOnlyList<string> Engines,
    IReadOnlyList<string>? AssemblyPaths = null,
    string? RepoRoot = null,
    string? SolutionPath = null,
    string? Configuration = null,
    (LayerId From, LayerId To)? FocusEdge = null,
    bool AllAnchors = false,
    bool IncludeAllowed = false);

public sealed class ArchitectureEngineRegistry
{
    private readonly Dictionary<string, IArchitectureEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IArchitectureEngine> _ordered = [];

    public ArchitectureEngineRegistry Register(IArchitectureEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        if (!_engines.ContainsKey(engine.Name))
            _ordered.Add(engine);
        _engines[engine.Name] = engine;
        return this;
    }

    public IReadOnlyList<IArchitectureEngine> Resolve(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
            return _ordered.Count > 0 ? [_ordered[0]] : throw new InvalidOperationException("No architecture engines registered.");

        var list = new List<IArchitectureEngine>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in names)
        {
            var norm = raw.Trim().ToLowerInvariant();
            if (norm == "all")
            {
                foreach (var eng in _ordered)
                {
                    if (seen.Add(eng.Name))
                        list.Add(eng);
                }
            }
            else
            {
                if (!_engines.TryGetValue(norm, out var eng))
                    throw new ArgumentException($"Unknown engine '{norm}'. Registered: {string.Join(" | ", _engines.Keys)}.");
                if (seen.Add(eng.Name))
                    list.Add(eng);
            }
        }

        return list;
    }
}

public static class LayerMatcher
{
    public static bool MatchesNamespaceOrGlob(string pattern, string target)
    {
        if (pattern.Contains('*') || pattern.Contains('?'))
            return MatchesGlob(pattern, target);

        return string.Equals(target, pattern, StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(pattern + ".", StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesGlob(string pattern, string value) =>
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), value.AsSpan(), ignoreCase: true);
}

public static class CycleDetector
{
    public static IReadOnlyList<IReadOnlyList<TNode>> FindCyclePaths<TNode>(
        IReadOnlyDictionary<TNode, HashSet<TNode>> graph,
        IComparer<TNode> orderComparer)
        where TNode : notnull
    {
        var state = new Dictionary<TNode, int>();
        var stack = new List<TNode>();
        var cycles = new List<IReadOnlyList<TNode>>();

        void Dfs(TNode node)
        {
            state[node] = 1;
            stack.Add(node);

            if (graph.TryGetValue(node, out var neighbors))
            {
                foreach (var next in neighbors.OrderBy(n => n, orderComparer))
                {
                    state.TryGetValue(next, out var s);
                    if (s == 1)
                    {
                        var startIdx = stack.IndexOf(next);
                        if (startIdx >= 0)
                            cycles.Add([.. stack.Skip(startIdx), next]);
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

        foreach (var node in graph.Keys.OrderBy(k => k, orderComparer))
        {
            if (!state.ContainsKey(node))
                Dfs(node);
        }

        return cycles;
    }

    public static List<string> FindCycles(Dictionary<string, HashSet<string>> graph) =>
        FindCyclePaths(graph, StringComparer.OrdinalIgnoreCase)
            .Select(p => string.Join(" -> ", p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
}

public static class ArchitectureKernel
{
    public static ArchitectureEngineOptions BuildEngineOptions(ArchitectureKernelRequest request) =>
        new(
            request.AssemblyPaths ?? [],
            request.Configuration,
            RepoRoot: request.RepoRoot,
            SolutionPath: request.SolutionPath,
            FocusEdge: request.FocusEdge,
            AllAnchors: request.AllAnchors);

    public static IReadOnlyList<EngineReport> Verify(
        ArchitectureSpec spec,
        ArchitectureEngineRegistry registry,
        ArchitectureKernelRequest request)
    {
        var engines = registry.Resolve(request.Engines);
        var options = BuildEngineOptions(request);

        var reports = new List<EngineReport>(engines.Count);
        foreach (var engine in engines)
            reports.Add(engine.Verify(spec, options));
        return reports;
    }

    public static ArchitectureScene BuildDeclaredScene(ArchitectureSpec spec, IReadOnlyList<EngineReport>? reports = null)
    {
        var failed = new HashSet<(LayerId From, LayerId To)>();
        if (reports is not null)
        {
            foreach (var report in reports)
            {
                foreach (var r in report.Results)
                {
                    if (!r.Passed && r.From is { } from && r.To is { } to)
                        failed.Add((from, to));
                }
            }
        }

        var nodes = spec.Layers
            .Select(l => new SceneNode(l.Id, l.Kind, GroupForLayer(l.Kind)))
            .ToArray();

        var edges = new List<SceneEdge>(spec.AllowRules.Count + failed.Count);
        foreach (var allow in spec.AllowRules)
            edges.Add(new SceneEdge(allow.From, allow.To, ActualEdgeStatus.Allowed, []));

        foreach (var forbid in spec.ForbidRules)
        {
            if (failed.Contains((forbid.From, forbid.To)))
                edges.Add(new SceneEdge(forbid.From, forbid.To, ActualEdgeStatus.Forbidden, []));
        }

        return new ArchitectureScene(spec.Name, IsActual: false, DarkCockpit: false, nodes, edges);
    }

    public static ArchitectureScene BuildActualScene(
        ArchitectureSpec spec,
        ArchitectureEngineRegistry registry,
        ArchitectureKernelRequest request)
    {
        var engines = registry.Resolve(request.Engines);
        var primary = engines[0];
        var options = BuildEngineOptions(request);
        var actualEdges = primary.DiscoverActualEdges(spec, options);

        return BuildActualSceneFromEdges(spec, actualEdges, includeAllowed: request.IncludeAllowed);
    }

    public static ArchitectureScene BuildActualSceneFromEdges(
        ArchitectureSpec spec,
        IReadOnlyList<ActualLayerEdge> actualEdges,
        bool includeAllowed = false)
    {
        var visible = includeAllowed
            ? actualEdges
            : actualEdges.Where(e => e.Status != ActualEdgeStatus.Allowed).ToArray();

        IReadOnlyList<LayerDef> visibleLayers;
        if (includeAllowed)
        {
            visibleLayers = spec.Layers;
        }
        else
        {
            var activeIds = new HashSet<LayerId>();
            foreach (var e in visible)
            {
                activeIds.Add(e.From);
                activeIds.Add(e.To);
            }
            visibleLayers = spec.Layers.Where(l => activeIds.Contains(l.Id)).ToArray();
        }

        var nodes = visibleLayers
            .Select(l => new SceneNode(l.Id, l.Kind, GroupForLayer(l.Kind)))
            .ToArray();

        var edges = visible
            .Select(e => new SceneEdge(e.From, e.To, e.Status, e.Projects))
            .ToArray();

        return new ArchitectureScene(
            spec.Name,
            IsActual: true,
            DarkCockpit: !includeAllowed,
            nodes,
            edges);
    }

    private static SceneGroup GroupForLayer(LayerKind kind) =>
        kind is LayerKind.External or LayerKind.Api ? SceneGroup.Boundaries : SceneGroup.Platform;
}
