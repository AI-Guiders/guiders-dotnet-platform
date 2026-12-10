using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.Notations.Bracket;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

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

public sealed record ActualLayerEdge(
    LayerId From,
    LayerId To,
    ActualEdgeStatus Status,
    IReadOnlyList<string> Projects)
{
    public int ProjectCount => Projects.Count;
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
    string? RepoRoot = null,
    string? SolutionPath = null,
    string? AssembliesDir = null,
    string? Configuration = null,
    (LayerId From, LayerId To)? FocusEdge = null,
    bool AllAnchors = false,
    bool IncludeAllowed = false);

public static class ArchitectureKernel
{
    public static IArchitectureEngine CreateEngine(string name) =>
        name.Trim().ToLowerInvariant() switch
        {
            "archunitnet" => new ArchUnitNetEngine(),
            "roslyn" => new RoslynEngine(),
            var other => throw new ArgumentException($"Unknown engine '{other}'. Supported: archunitnet | roslyn | all."),
        };

    public static IReadOnlyList<IArchitectureEngine> ResolveEngines(IReadOnlyList<string> engineNames)
    {
        if (engineNames.Count == 0)
            return [new ArchUnitNetEngine()];

        var list = new List<IArchitectureEngine>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in engineNames)
        {
            var norm = raw.Trim().ToLowerInvariant();
            if (norm == "all")
            {
                if (seen.Add("archunitnet")) list.Add(new ArchUnitNetEngine());
                if (seen.Add("roslyn")) list.Add(new RoslynEngine());
            }
            else if (seen.Add(norm))
            {
                list.Add(CreateEngine(norm));
            }
        }

        return list;
    }

    public static ArchitectureEngineOptions BuildEngineOptions(
        IReadOnlyList<IArchitectureEngine> engines,
        ArchitectureKernelRequest request)
    {
        IReadOnlyList<string> assemblyPaths = [];
        if (engines.Any(e => e is ArchUnitNetEngine))
        {
            assemblyPaths =
                !string.IsNullOrWhiteSpace(request.AssembliesDir)
                    ? AssemblyDiscovery.DiscoverFromDirectory(request.AssembliesDir)
                    : !string.IsNullOrWhiteSpace(request.RepoRoot)
                        ? AssemblyDiscovery.DiscoverFromRepoRoot(request.RepoRoot, request.Configuration)
                        : throw new ArgumentException("Either --root <repoRoot> or --assemblies <dir> is required.");
        }
        else if (string.IsNullOrWhiteSpace(request.RepoRoot) && string.IsNullOrWhiteSpace(request.SolutionPath))
        {
            throw new ArgumentException("--root <repoRoot> or --solution <slnx|sln> is required for roslyn engine.");
        }

        return new ArchitectureEngineOptions(
            assemblyPaths,
            request.Configuration,
            RepoRoot: request.RepoRoot,
            SolutionPath: request.SolutionPath,
            FocusEdge: request.FocusEdge,
            AllAnchors: request.AllAnchors);
    }

    public static IReadOnlyList<EngineReport> Verify(ArchitectureSpec spec, ArchitectureKernelRequest request)
    {
        var engines = ResolveEngines(request.Engines);
        var options = BuildEngineOptions(engines, request);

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

    public static ArchitectureScene BuildActualScene(ArchitectureSpec spec, ArchitectureKernelRequest request)
    {
        var engines = ResolveEngines(request.Engines);
        var primary = engines[0];
        var options = BuildEngineOptions([primary], request);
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
