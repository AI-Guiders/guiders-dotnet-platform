using System.Numerics;

namespace AIGuiders.Platform.Execution.Architecture;

public sealed record ObservedLayerStats(
    int ProjectCount,
    int TypeCount);

public sealed record ObservedLayerEdge(
    LayerId From,
    LayerId To,
    IReadOnlyList<string> Projects,
    IReadOnlyList<ViolationWitness> Witnesses)
{
    public int ProjectCount => Projects.Count;
}

public sealed record ObservedDependencyGraph(
    IReadOnlyDictionary<string, HashSet<string>> EdgesByProject,
    IReadOnlyDictionary<string, IReadOnlySet<LayerId>> LayersByProject);

public sealed record ObservedArchitecture(
    string EngineName,
    int LoadedAssemblyCount,
    int LoadedTypeCount,
    IReadOnlyDictionary<LayerId, ObservedLayerStats> LayerStats,
    IReadOnlyList<ObservedLayerEdge> Edges,
    ObservedDependencyGraph ProjectGraph,
    IReadOnlyList<ViolationWitness> Warnings);

public sealed class ArchitecturePolicy
{
    private readonly ArchitectureSpec _spec;
    private readonly Dictionary<LayerId, int> _indexById;
    private readonly ulong _internalMask;
    private readonly ulong[] _allowedMask;
    private readonly ulong[] _deniedMask;
    private readonly ulong[] _defaultDenyMask;
    private readonly List<EffectiveRule> _rules;
    private readonly List<ArchCheckResult> _invalidRuleResults;

    private sealed record EffectiveRule(
        LayerId From,
        LayerId To,
        string KindLabel,
        string? DocComment);

    public ArchitecturePolicy(ArchitectureSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _spec = spec;

        var layers = spec.Layers;
        if (layers.Count > 64)
            throw new NotSupportedException($"ArchitecturePolicy supports up to 64 layers (got {layers.Count}).");

        _indexById = new Dictionary<LayerId, int>(layers.Count);
        ulong internalMask = 0;

        for (var i = 0; i < layers.Count; i++)
        {
            _indexById[layers[i].Id] = i;
            if (layers[i].Kind is LayerKind.Assembly or LayerKind.Namespace)
                internalMask |= 1UL << i;
        }

        _internalMask = internalMask;
        _allowedMask = new ulong[layers.Count];
        _deniedMask = new ulong[layers.Count];
        _defaultDenyMask = new ulong[layers.Count];
        _rules = [];
        _invalidRuleResults = [];

        foreach (var allow in spec.AllowRules)
        {
            if (_indexById.TryGetValue(allow.From, out var fIdx)
                && _indexById.TryGetValue(allow.To, out var tIdx))
            {
                _allowedMask[fIdx] |= 1UL << tIdx;
            }
        }

        foreach (var deny in spec.DenyRules)
        {
            if (!_indexById.TryGetValue(deny.From, out var fIdx)
                || !_indexById.TryGetValue(deny.To, out var tIdx))
            {
                _invalidRuleResults.Add(new ArchCheckResult(
                    $"deny {deny.From} -> {deny.To}",
                    deny.From,
                    deny.To,
                    false,
                    false,
                    $"Unknown layer in deny rule '{deny.From} -> {deny.To}'.",
                    deny.DocComment,
                    []));
                continue;
            }

            _deniedMask[fIdx] |= 1UL << tIdx;
            _rules.Add(new EffectiveRule(deny.From, deny.To, "deny", deny.DocComment));
        }

        if (spec.DefaultPolicy == DefaultLayerPolicy.Deny)
        {
            foreach (var fIdx in EnumerateBits(_internalMask))
            {
                var selfBit = 1UL << fIdx;
                _defaultDenyMask[fIdx] = _internalMask & ~selfBit & ~_allowedMask[fIdx];
                foreach (var tIdx in EnumerateBits(_defaultDenyMask[fIdx] & ~_deniedMask[fIdx]))
                {
                    _rules.Add(new EffectiveRule(
                        layers[fIdx].Id,
                        layers[tIdx].Id,
                        "default_deny",
                        null));
                }
            }
        }
    }

    public ActualEdgeStatus ClassifyEdge(LayerId from, LayerId to)
    {
        if (!_indexById.TryGetValue(from, out var fIdx)
            || !_indexById.TryGetValue(to, out var tIdx))
        {
            return ActualEdgeStatus.Undeclared;
        }

        var bit = 1UL << tIdx;
        if (((_deniedMask[fIdx] | _defaultDenyMask[fIdx]) & bit) != 0)
            return ActualEdgeStatus.Denied;
        if ((_allowedMask[fIdx] & bit) != 0)
            return ActualEdgeStatus.Allowed;
        return ActualEdgeStatus.Undeclared;
    }

    public EngineReport Evaluate(
        ObservedArchitecture observed,
        (LayerId From, LayerId To)? focusEdge = null)
    {
        ArgumentNullException.ThrowIfNull(observed);

        var results = new List<ArchCheckResult>();

        if (observed.LoadedAssemblyCount == 0 && observed.Warnings.Count > 0)
        {
            return new EngineReport(
                observed.EngineName,
                0,
                0,
                [new ArchCheckResult("discover", null, null, false, false, observed.Warnings[0].TargetSymbol, null, observed.Warnings)]);
        }

        if (observed.Warnings.Count > 0)
        {
            results.Add(new ArchCheckResult(
                "load-warnings",
                null,
                null,
                true,
                true,
                $"Skipped {observed.Warnings.Count} unit(s) on load.",
                null,
                observed.Warnings));
        }

        results.AddRange(_invalidRuleResults);

        var edgeByPair = observed.Edges.ToDictionary(e => (e.From, e.To));
        var scopedRules = focusEdge is { } focus
            ? _rules.Where(r => r.From.Equals(focus.From) && r.To.Equals(focus.To))
            : _rules;

        foreach (var rule in scopedRules)
        {
            var ruleId = $"{rule.KindLabel} {rule.From} -> {rule.To}";
            observed.LayerStats.TryGetValue(rule.From, out var stats);
            var unitCount = stats is null ? 0 : Math.Max(stats.ProjectCount, stats.TypeCount);

            if (unitCount == 0)
            {
                results.Add(new ArchCheckResult(
                    ruleId,
                    rule.From,
                    rule.To,
                    true,
                    true,
                    $"Skipped '{ruleId}': layer '{rule.From}' matched 0 units.",
                    rule.DocComment,
                    []));
                continue;
            }

            if (edgeByPair.TryGetValue((rule.From, rule.To), out var hit) && hit.ProjectCount > 0)
            {
                results.Add(new ArchCheckResult(
                    ruleId,
                    rule.From,
                    rule.To,
                    false,
                    false,
                    $"FAIL {ruleId} ({hit.ProjectCount} unit(s), {hit.Witnesses.Count} witness(es))",
                    rule.DocComment,
                    hit.Witnesses));
                continue;
            }

            var checkedDesc = stats!.ProjectCount > 0
                ? $"{stats.ProjectCount} projects, {stats.TypeCount} types checked"
                : $"{stats.TypeCount} types checked";

            results.Add(new ArchCheckResult(
                ruleId,
                rule.From,
                rule.To,
                true,
                false,
                $"PASS {ruleId} ({checkedDesc})",
                rule.DocComment,
                []));
        }

        if (_spec.NoCycles.Count > 0 && focusEdge is null)
            results.AddRange(EvaluateCycles(observed.ProjectGraph));

        return new EngineReport(
            observed.EngineName,
            observed.LoadedAssemblyCount,
            observed.LoadedTypeCount,
            results);
    }

    public ArchitectureScene BuildDeclaredScene(IReadOnlyList<EngineReport>? reports = null)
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

        var nodes = _spec.Layers
            .Select(l => new SceneNode(l.Id, l.Kind, GroupForLayer(l.Kind)))
            .ToArray();

        var edges = new List<SceneEdge>(_spec.AllowRules.Count + failed.Count);
        foreach (var allow in _spec.AllowRules)
            edges.Add(new SceneEdge(allow.From, allow.To, ActualEdgeStatus.Allowed, []));

        foreach (var deny in _spec.DenyRules)
        {
            if (failed.Contains((deny.From, deny.To)))
                edges.Add(new SceneEdge(deny.From, deny.To, ActualEdgeStatus.Denied, []));
        }

        return new ArchitectureScene(_spec.Name, IsActual: false, DarkCockpit: false, nodes, edges);
    }

    public ArchitectureScene BuildActualScene(ObservedArchitecture observed, bool includeAllowed = false)
    {
        ArgumentNullException.ThrowIfNull(observed);

        var classified = observed.Edges
            .Select(e => new SceneEdge(e.From, e.To, ClassifyEdge(e.From, e.To), e.Projects))
            .ToArray();

        var visible = includeAllowed
            ? classified
            : classified.Where(e => e.Status != ActualEdgeStatus.Allowed).ToArray();

        IReadOnlyList<LayerDef> visibleLayers;
        if (includeAllowed)
        {
            visibleLayers = _spec.Layers;
        }
        else
        {
            var activeIds = new HashSet<LayerId>();
            foreach (var e in visible)
            {
                activeIds.Add(e.From);
                activeIds.Add(e.To);
            }
            visibleLayers = _spec.Layers.Where(l => activeIds.Contains(l.Id)).ToArray();
        }

        var nodes = visibleLayers
            .Select(l => new SceneNode(l.Id, l.Kind, GroupForLayer(l.Kind)))
            .ToArray();

        return new ArchitectureScene(
            _spec.Name,
            IsActual: true,
            DarkCockpit: !includeAllowed,
            nodes,
            visible);
    }

    private IEnumerable<ArchCheckResult> EvaluateCycles(ObservedDependencyGraph projectGraph)
    {
        var scopedLayers = new HashSet<LayerId>();
        foreach (var id in _spec.NoCycles)
        {
            if (!_indexById.ContainsKey(id))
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
            scopedLayers.Add(id);
        }

        var scopedNodes = projectGraph.LayersByProject
            .Where(kv => kv.Value.Any(scopedLayers.Contains))
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var scopedEdges = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in scopedNodes)
            scopedEdges[node] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in scopedNodes)
        {
            if (!projectGraph.EdgesByProject.TryGetValue(node, out var targets))
                continue;

            var adj = scopedEdges[node];
            foreach (var target in targets)
            {
                if (!string.Equals(node, target, StringComparison.OrdinalIgnoreCase) && scopedNodes.Contains(target))
                    adj.Add(target);
            }
        }

        var cycles = CycleDetector.FindCycles(scopedEdges);
        if (cycles.Count == 0)
        {
            yield return new ArchCheckResult(
                "no_cycles",
                null,
                null,
                true,
                false,
                $"PASS no_cycles ({scopedNodes.Count} units checked)",
                null,
                []);
        }
        else
        {
            var witnesses = cycles
                .Select(c => new ViolationWitness("cycle", c, FallbackLocation: c))
                .ToArray();
            yield return new ArchCheckResult(
                "no_cycles",
                null,
                null,
                false,
                false,
                $"FAIL no_cycles ({cycles.Count} cycle(s) found)",
                null,
                witnesses);
        }
    }

    private static SceneGroup GroupForLayer(LayerKind kind) =>
        kind is LayerKind.External or LayerKind.Api ? SceneGroup.Boundaries : SceneGroup.Platform;

    private static IEnumerable<int> EnumerateBits(ulong mask)
    {
        while (mask != 0)
        {
            var bitIndex = BitOperations.TrailingZeroCount(mask);
            yield return bitIndex;
            mask &= mask - 1;
        }
    }
}
