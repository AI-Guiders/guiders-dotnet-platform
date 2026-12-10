using System.IO.Enumeration;
using System.Reflection;
using System.Runtime.Loader;
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

public sealed record ArchitectureEngineOptions(
    IReadOnlyList<string> AssemblyPaths,
    string? Configuration = null,
    string? RepoRoot = null,
    IReadOnlyList<string>? ProjectPaths = null,
    IReadOnlyList<RoslynSourceProject>? InlineProjects = null,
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

public interface IArchitectureEngine
{
    string Name { get; }
    EngineReport Verify(ArchitectureSpec spec, ArchitectureEngineOptions options);
    IReadOnlyList<ActualLayerEdge> DiscoverActualEdges(ArchitectureSpec spec, ArchitectureEngineOptions options);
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

    public IReadOnlyList<ActualLayerEdge> DiscoverActualEdges(ArchitectureSpec spec, ArchitectureEngineOptions options)
    {
        if (options.AssemblyPaths.Count == 0)
            return [];

        var architecture = LoadArchitecture(options.AssemblyPaths, out _, out _);
        var matrix = new LayerBitMatrix(spec);
        var index = BuildInteractionIndex(matrix, architecture, collectSamples: false, options);

        return index.BuildActualEdges(matrix);
    }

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

        var architecture = LoadArchitecture(options.AssemblyPaths, out var loadErrors, out var loadedCount);
        var matrix = new LayerBitMatrix(spec);
        var results = new List<ArchCheckResult>();

        if (loadErrors.Count > 0)
        {
            var warnings = loadErrors.Select(e => new ViolationWitness("load", e, FallbackLocation: e)).ToArray();
            results.Add(new ArchCheckResult(
                "load-warnings",
                null,
                null,
                true,
                true,
                $"Skipped {loadErrors.Count} assemblies on load.",
                null,
                warnings));
        }

        var index = BuildInteractionIndex(matrix, architecture, collectSamples: true, options);

        foreach (var forbid in spec.ForbidRules)
        {
            if (options.FocusEdge is { } focus
                && (!forbid.From.Equals(focus.From) || !forbid.To.Equals(focus.To)))
            {
                continue;
            }

            if (!matrix.IndexById.TryGetValue(forbid.From, out var fromIdx)
                || !matrix.IndexById.TryGetValue(forbid.To, out var toIdx))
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

            results.Add(EvaluateFromIndex(matrix, index, fromIdx, toIdx, forbid.DocComment, "forbid"));
        }

        if (spec.StrictAllow)
        {
            foreach (var fromIdx in LayerBitMatrix.EnumerateBits(matrix.InternalMask))
            {
                foreach (var toIdx in LayerBitMatrix.EnumerateBits(matrix.StrictAllowedMask[fromIdx]))
                {
                    var fromLayer = matrix.Layers[fromIdx];
                    var toLayer = matrix.Layers[toIdx];
                    if (options.FocusEdge is { } focus
                        && (!fromLayer.Id.Equals(focus.From) || !toLayer.Id.Equals(focus.To)))
                    {
                        continue;
                    }

                    results.Add(EvaluateFromIndex(matrix, index, fromIdx, toIdx, null, "strict_allow"));
                }
            }
        }

        if (spec.NoCycles.Count > 0 && options.FocusEdge is null)
        {
            results.AddRange(EvaluateAssemblyCycles(matrix, architecture, spec.NoCycles));
        }

        return new EngineReport(Name, loadedCount, architecture.Types.Count(), results);
    }

    private static ArchUnitNET.Domain.Architecture LoadArchitecture(
        IReadOnlyList<string> assemblyPaths,
        out List<string> loadErrors,
        out int loadedCount)
    {
        var searchDirs = assemblyPaths
            .Select(Path.GetDirectoryName)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToArray();

        var alc = new ProbeLoadContext(searchDirs);
        var loaded = new List<System.Reflection.Assembly>(assemblyPaths.Count);
        loadErrors = [];

        foreach (var path in assemblyPaths)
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

        loadedCount = loaded.Count;
        return new ArchLoader().LoadAssemblies(loaded.ToArray()).Build();
    }

    private sealed class TypeInteractionIndex(int layerCount)
    {
        public int[] LayerTypeCounts { get; } = new int[layerCount];
        public HashSet<string>[,] EdgeAssemblies { get; } = CreateAssemblyMatrix(layerCount);
        public List<ViolationWitness>?[,] EdgeSamples { get; } = new List<ViolationWitness>?[layerCount, layerCount];
        public HashSet<(string SourceType, string TargetType)>?[,] EdgeSampleSeen { get; } =
            new HashSet<(string, string)>?[layerCount, layerCount];

        private static HashSet<string>[,] CreateAssemblyMatrix(int n)
        {
            var m = new HashSet<string>[n, n];
            for (var i = 0; i < n; i++)
                for (var j = 0; j < n; j++)
                    m[i, j] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return m;
        }

        public IReadOnlyList<ActualLayerEdge> BuildActualEdges(LayerBitMatrix matrix)
        {
            var list = new List<ActualLayerEdge>();
            var n = matrix.Layers.Count;

            for (var i = 0; i < n; i++)
            {
                for (var j = 0; j < n; j++)
                {
                    if (i == j)
                        continue;

                    var asms = EdgeAssemblies[i, j];
                    if (asms.Count == 0)
                        continue;

                    var bit = 1UL << j;
                    var status = (matrix.ForbiddenMask[i] & bit) != 0
                        ? ActualEdgeStatus.Forbidden
                        : (matrix.AllowedMask[i] & bit) != 0
                            ? ActualEdgeStatus.Allowed
                            : ActualEdgeStatus.Undeclared;

                    var projects = asms.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToArray();
                    list.Add(new ActualLayerEdge(
                        matrix.Layers[i].Id,
                        matrix.Layers[j].Id,
                        status,
                        projects));
                }
            }

            return list;
        }
    }

    private static TypeInteractionIndex BuildInteractionIndex(
        LayerBitMatrix matrix,
        ArchUnitNET.Domain.Architecture architecture,
        bool collectSamples,
        ArchitectureEngineOptions options)
    {
        var n = matrix.Layers.Count;
        var index = new TypeInteractionIndex(n);
        var matchCache = new Dictionary<(string Asm, string Ns, string Full), ulong>(TypeKeyComparer.OrdinalIgnoreCase);

        var perAsmQuota = options.AllAnchors || options.FocusEdge is not null ? int.MaxValue : 2;
        var totalSampleCap = options.AllAnchors || options.FocusEdge is not null ? int.MaxValue : 25;

        var ruleTargetMask = new ulong[n];
        for (var i = 0; i < n; i++)
            ruleTargetMask[i] = matrix.ForbiddenMask[i] | matrix.StrictAllowedMask[i];

        if (options.FocusEdge is { } focus
            && matrix.IndexById.TryGetValue(focus.From, out var fIdx)
            && matrix.IndexById.TryGetValue(focus.To, out var tIdx))
        {
            for (var i = 0; i < n; i++)
                ruleTargetMask[i] = i == fIdx ? (1UL << tIdx) : 0UL;
        }

        ulong MatchMaskCached(IType type)
        {
            var asm = ShortAssemblyName(type.Assembly?.Name);
            var ns = type.Namespace?.FullName ?? "";
            var full = type.FullName ?? "";
            var key = (asm, ns, full);
            if (matchCache.TryGetValue(key, out var cached))
                return cached;

            ulong mask = 0;
            for (var i = 0; i < n; i++)
            {
                if (MatchesLayerParts(asm, ns, full, matrix.Layers[i]))
                    mask |= 1UL << i;
            }

            matchCache[key] = mask;
            return mask;
        }

        var asmFromMasks = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var asmTargetMasksDiffAsm = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var asmTargetMasksSameAsm = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var asmSampleCount = new Dictionary<(string Asm, int From, int To), int>();

        foreach (var type in architecture.Types)
        {
            var fromMask = MatchMaskCached(type) & matrix.InternalMask;
            if (fromMask == 0)
                continue;

            var fromAsm = ShortAssemblyName(type.Assembly?.Name);
            foreach (var fi in LayerBitMatrix.EnumerateBits(fromMask))
                index.LayerTypeCounts[fi]++;

            if (!string.IsNullOrEmpty(fromAsm))
            {
                asmFromMasks.TryGetValue(fromAsm, out var prevFrom);
                asmFromMasks[fromAsm] = prevFrom | fromMask;
            }

            ulong needSampleMask = 0;
            if (collectSamples)
            {
                foreach (var fi in LayerBitMatrix.EnumerateBits(fromMask))
                    needSampleMask |= ruleTargetMask[fi];
            }

            ulong typeDiffAsmMask = 0;
            ulong typeSameAsmMask = 0;

            foreach (var dep in type.Dependencies)
            {
                if (dep.Target is GenericParameter || dep.Target is null)
                    continue;

                var toMask = MatchMaskCached(dep.Target);
                if (toMask == 0)
                    continue;

                var toAsm = ShortAssemblyName(dep.Target.Assembly?.Name);
                var isSameAsm = string.Equals(fromAsm, toAsm, StringComparison.OrdinalIgnoreCase);

                if (isSameAsm)
                    typeSameAsmMask |= toMask & ~matrix.AssemblyLayerMask;
                else
                    typeDiffAsmMask |= toMask;

                var hitMask = toMask & needSampleMask;
                if (hitMask != 0)
                {
                    var witness = new ViolationWitness(
                        fromAsm,
                        dep.Target.FullName ?? dep.Target.Name,
                        FallbackLocation: type.FullName);

                    RecordViolationSamples(
                        matrix,
                        index,
                        fromMask,
                        hitMask,
                        isSameAsm,
                        fromAsm,
                        type.FullName ?? "",
                        witness,
                        perAsmQuota,
                        totalSampleCap,
                        asmSampleCount,
                        ruleTargetMask);
                }
            }

            if (!string.IsNullOrEmpty(fromAsm))
            {
                if (typeDiffAsmMask != 0)
                {
                    asmTargetMasksDiffAsm.TryGetValue(fromAsm, out var prev);
                    asmTargetMasksDiffAsm[fromAsm] = prev | typeDiffAsmMask;
                }
                if (typeSameAsmMask != 0)
                {
                    asmTargetMasksSameAsm.TryGetValue(fromAsm, out var prev);
                    asmTargetMasksSameAsm[fromAsm] = prev | typeSameAsmMask;
                }
            }
        }

        foreach (var (asm, fromMask) in asmFromMasks)
        {
            asmTargetMasksDiffAsm.TryGetValue(asm, out var diffMask);
            asmTargetMasksSameAsm.TryGetValue(asm, out var sameMask);

            foreach (var fi in LayerBitMatrix.EnumerateBits(fromMask))
            {
                var combinedTo = (diffMask | sameMask) & ~(1UL << fi);
                foreach (var ti in LayerBitMatrix.EnumerateBits(combinedTo))
                {
                    if ((matrix.AssemblyLayerMask & (1UL << fi)) != 0
                        && (matrix.AssemblyLayerMask & (1UL << ti)) != 0
                        && (diffMask & (1UL << ti)) == 0)
                    {
                        continue;
                    }

                    index.EdgeAssemblies[fi, ti].Add(asm);
                }
            }
        }

        return index;
    }

    private static void RecordViolationSamples(
        LayerBitMatrix matrix,
        TypeInteractionIndex index,
        ulong fromMask,
        ulong hitMask,
        bool isSameAsm,
        string fromAsm,
        string sourceTypeFullName,
        ViolationWitness witness,
        int perAsmQuota,
        int totalSampleCap,
        Dictionary<(string Asm, int From, int To), int> asmSampleCount,
        ulong[] ruleTargetMask)
    {
        foreach (var fi in LayerBitMatrix.EnumerateBits(fromMask))
        {
            var effectiveHit = hitMask & ruleTargetMask[fi] & ~(1UL << fi);
            if (isSameAsm && (matrix.AssemblyLayerMask & (1UL << fi)) != 0)
                effectiveHit &= ~matrix.AssemblyLayerMask;

            foreach (var ti in LayerBitMatrix.EnumerateBits(effectiveHit))
            {
                var samples = index.EdgeSamples[fi, ti];
                if (samples is not null && samples.Count >= totalSampleCap)
                    continue;

                var qKey = (fromAsm, fi, ti);
                asmSampleCount.TryGetValue(qKey, out var used);
                if (used >= perAsmQuota)
                    continue;

                samples ??= index.EdgeSamples[fi, ti] = [];
                var seen = index.EdgeSampleSeen[fi, ti] ??= new HashSet<(string, string)>();
                if (seen.Add((sourceTypeFullName, witness.TargetSymbol)))
                {
                    samples.Add(witness);
                    asmSampleCount[qKey] = used + 1;
                }
            }
        }
    }

    private static ArchCheckResult EvaluateFromIndex(
        LayerBitMatrix matrix,
        TypeInteractionIndex index,
        int fromIdx,
        int toIdx,
        string? docComment,
        string kindLabel)
    {
        var fromId = matrix.Layers[fromIdx].Id;
        var toId = matrix.Layers[toIdx].Id;
        var ruleId = $"{kindLabel} {fromId} -> {toId}";
        var fromCount = index.LayerTypeCounts[fromIdx];

        if (fromCount == 0)
        {
            return new ArchCheckResult(
                ruleId,
                fromId,
                toId,
                true,
                true,
                $"Skipped '{ruleId}': layer '{fromId}' matched 0 types in loaded assemblies.",
                docComment,
                []);
        }

        var samples = index.EdgeSamples[fromIdx, toIdx];
        if (samples is { Count: > 0 })
        {
            var asmsCount = index.EdgeAssemblies[fromIdx, toIdx].Count;
            return new ArchCheckResult(
                ruleId,
                fromId,
                toId,
                false,
                false,
                $"FAIL {ruleId} ({asmsCount} assemblies, {samples.Count} sample(s))",
                docComment,
                samples);
        }

        return new ArchCheckResult(
            ruleId,
            fromId,
            toId,
            true,
            false,
            $"PASS {ruleId} ({fromCount} types checked)",
            docComment,
            []);
    }

    private static IEnumerable<ArchCheckResult> EvaluateAssemblyCycles(
        LayerBitMatrix matrix,
        ArchUnitNET.Domain.Architecture architecture,
        IReadOnlyList<LayerId> cycleLayerIds)
    {
        ulong scopedMask = 0;
        foreach (var id in cycleLayerIds)
        {
            if (!matrix.IndexById.TryGetValue(id, out var idx))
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
            scopedMask |= 1UL << idx;
        }

        var matchCache = new Dictionary<(string Asm, string Ns, string Full), bool>(TypeKeyComparer.OrdinalIgnoreCase);

        bool IsInScope(IType t)
        {
            var asm = ShortAssemblyName(t.Assembly?.Name);
            var ns = t.Namespace?.FullName ?? "";
            var full = t.FullName ?? "";
            var key = (asm, ns, full);
            if (matchCache.TryGetValue(key, out var cached))
                return cached;

            var hit = false;
            foreach (var idx in LayerBitMatrix.EnumerateBits(scopedMask))
            {
                if (MatchesLayerParts(asm, ns, full, matrix.Layers[idx]))
                {
                    hit = true;
                    break;
                }
            }
            matchCache[key] = hit;
            return hit;
        }

        var scopedTypes = architecture.Types.Where(IsInScope).ToArray();
        var assemblyNames = scopedTypes
            .Select(t => ShortAssemblyName(t.Assembly?.Name))
            .Where(n => !string.IsNullOrWhiteSpace(n))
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
                if (dep.Target is GenericParameter || dep.Target is null)
                    continue;

                var toAsm = ShortAssemblyName(dep.Target.Assembly?.Name);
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

    internal static List<string> FindCycles(Dictionary<string, HashSet<string>> graph)
    {
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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

    internal static bool MatchesLayer(IType type, LayerDef layer) =>
        MatchesLayerParts(
            ShortAssemblyName(type.Assembly?.Name),
            type.Namespace?.FullName ?? "",
            type.FullName ?? "",
            layer);

    internal static bool MatchesLayerParts(string asmName, string nsName, string fullName, LayerDef layer)
    {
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

    private sealed class TypeKeyComparer : IEqualityComparer<(string Asm, string Ns, string Full)>
    {
        public static readonly TypeKeyComparer OrdinalIgnoreCase = new();

        public bool Equals((string Asm, string Ns, string Full) x, (string Asm, string Ns, string Full) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Asm, y.Asm)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Ns, y.Ns)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Full, y.Full);

        public int GetHashCode((string Asm, string Ns, string Full) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Asm),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Ns),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Full));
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
