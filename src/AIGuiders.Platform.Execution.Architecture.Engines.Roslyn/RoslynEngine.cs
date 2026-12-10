using System.Collections.Concurrent;
using System.Numerics;
using System.Xml.Linq;
using AIGuiders.Platform.Execution.Ide.Session;
using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Ide.Session;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.Notations.Bracket;
using AIGuiders.Platform.Modeling.Paths;
using DotNetWorkspace.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using GdlDotNet = AIGuiders.Platform.Modeling.Ide.Session.DotNetLanguage;

using AIGuiders.Platform.Execution.Architecture;

namespace AIGuiders.Platform.Execution.Architecture.Engines.Roslyn;

public sealed record RoslynSourceFile(
    string Path,
    string Text,
    bool IsGenerated = false);

public sealed record RoslynSourceProject(
    string AssemblyName,
    string RootNamespace,
    string? ProjectPath,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences,
    IReadOnlyList<RoslynSourceFile> Sources,
    IReadOnlyList<string> MetadataReferencePaths,
    ProjectId? Id = null,
    IReadOnlyList<ProjectId>? ProjectReferenceIds = null)
{
    public ProjectId EffectiveId =>
        Id ?? AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.create(LogicalPath.Create(AssemblyName));
}

public static class RoslynSessionLoader
{
    private const string DefaultImplicitUsingsText = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    public static string? ResolveSolutionAnchor(string repoRoot)
    {
        if (!Directory.Exists(repoRoot))
            return null;

        var slnx = Directory.EnumerateFiles(repoRoot, "*.slnx", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (slnx is not null)
            return slnx;

        return Directory.EnumerateFiles(repoRoot, "*.sln", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public static IReadOnlyList<RoslynSourceProject> LoadFromSolutionOrRoot(
        string? solutionPath,
        string? repoRoot,
        string? preferredConfig = null)
    {
        var anchor = !string.IsNullOrWhiteSpace(solutionPath)
            ? Path.GetFullPath(solutionPath)
            : !string.IsNullOrWhiteSpace(repoRoot)
                ? ResolveSolutionAnchor(Path.GetFullPath(repoRoot))
                : null;

        if (anchor is null || !File.Exists(anchor))
            return [];

        var filterToSrc = string.IsNullOrWhiteSpace(solutionPath)
            && !string.IsNullOrWhiteSpace(repoRoot)
            && Directory.Exists(Path.Combine(repoRoot, "src"));
        var srcPrefix = filterToSrc
            ? Path.GetFullPath(Path.Combine(repoRoot!, "src")) + Path.DirectorySeparatorChar
            : null;

        var runtime = DotNetSlnxGraphSources.LoadRuntime(anchor, MapModule.Empty<string, string>());
        return FromSessionRuntime(runtime, srcPrefix, preferredConfig);
    }

    public static IReadOnlyList<RoslynSourceProject> LoadProjects(
        IReadOnlyList<string> projectPaths,
        string? preferredConfig = null)
    {
        var projects = new List<RoslynSourceProject>(projectPaths.Count);
        foreach (var path in projectPaths)
        {
            if (!File.Exists(path))
                continue;
            var runtime = DotNetSlnxGraphSources.LoadRuntime(Path.GetFullPath(path), MapModule.Empty<string, string>());
            projects.AddRange(FromSessionRuntime(runtime, srcPrefix: null, preferredConfig));
        }

        return projects
            .GroupBy(p => p.EffectiveId)
            .Select(g => g.First())
            .ToArray();
    }

    public static IReadOnlyList<RoslynSourceProject> FromSessionRuntime(
        SessionRuntime runtime,
        string? srcPrefix = null,
        string? preferredConfig = null)
    {
        var configOrder = string.IsNullOrWhiteSpace(preferredConfig)
            ? new[] { "Debug", "Release" }
            : [preferredConfig, string.Equals(preferredConfig, "Release", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Release"];

        var csharpNodes = runtime.Session.Graph.Projects
            .Where(p => p.Kind is ProjectKind.DotNet dn && dn.Item.Language.Equals(GdlDotNet.CSharp))
            .Where(p => srcPrefix is null || Path.GetFullPath(p.AbsolutePath).StartsWith(srcPrefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var metaByProjectId = new Dictionary<ProjectId, (string AssemblyName, string RootNamespace, bool ImplicitUsings, IReadOnlyList<string> Packages)>();
        foreach (var p in runtime.Session.Graph.Projects)
            metaByProjectId[p.Id] = ReadProjectMetadata(p.AbsolutePath);

        var projectRefIdsByProjectId = new Dictionary<ProjectId, List<ProjectId>>();
        var projectRefNamesByProjectId = new Dictionary<ProjectId, List<string>>();
        foreach (var rel in SolutionGraphModule.projectRefEdges(runtime.Session.Graph))
        {
            if (rel.From is not GraphNodeRef.SessionProject fromNode || rel.To is not GraphNodeRef.SessionProject toNode)
                continue;
            if (!metaByProjectId.TryGetValue(toNode.Item, out var targetMeta))
                continue;

            if (!projectRefIdsByProjectId.TryGetValue(fromNode.Item, out var idList))
            {
                idList = [];
                projectRefIdsByProjectId[fromNode.Item] = idList;
            }
            if (!idList.Contains(toNode.Item))
                idList.Add(toNode.Item);

            if (!projectRefNamesByProjectId.TryGetValue(fromNode.Item, out var nameList))
            {
                nameList = [];
                projectRefNamesByProjectId[fromNode.Item] = nameList;
            }
            if (!nameList.Contains(targetMeta.AssemblyName, StringComparer.OrdinalIgnoreCase))
                nameList.Add(targetMeta.AssemblyName);
        }

        var sourcesByOwner = new Dictionary<ProjectId, List<(string Path, string Text)>>();
        foreach (var kv in runtime.Registry)
        {
            if (!runtime.Contents.TryGetValue(kv.Key, out var content))
                continue;

            if (!sourcesByOwner.TryGetValue(kv.Value.Owner, out var list))
            {
                list = [];
                sourcesByOwner[kv.Value.Owner] = list;
            }
            list.Add((kv.Value.Path.Value, content.text));
        }

        var binSegment = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        var objSegment = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        var result = new List<RoslynSourceProject>(csharpNodes.Length);

        foreach (var node in csharpNodes)
        {
            var fullProjPath = Path.GetFullPath(node.AbsolutePath);
            var projectDir = Path.GetDirectoryName(fullProjPath)!;
            var meta = metaByProjectId[node.Id];

            var refIds = projectRefIdsByProjectId.TryGetValue(node.Id, out var idList)
                ? (IReadOnlyList<ProjectId>)idList
                : [];
            var refNames = projectRefNamesByProjectId.TryGetValue(node.Id, out var nameList)
                ? (IReadOnlyList<string>)nameList
                : [];

            var rawDocs = sourcesByOwner.TryGetValue(node.Id, out var docList)
                ? docList
                : [];

            var sources = new List<RoslynSourceFile>();
            foreach (var (docPath, text) in rawDocs.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (!docPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rel = docPath.AsSpan(Math.Min(projectDir.Length, docPath.Length));
                if (rel.Contains(binSegment, StringComparison.OrdinalIgnoreCase)
                    || rel.Contains(objSegment, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                sources.Add(new RoslynSourceFile(docPath, text, IsGenerated: false));
            }

            var metadataRefs = CollectMetadataReferences(fullProjPath, projectDir, meta.AssemblyName, configOrder, out var matchedConfig);

            var globalUsingsAdded = false;
            if (matchedConfig is not null)
            {
                var objDir = Path.Combine(projectDir, "obj", matchedConfig, "net11.0");
                if (Directory.Exists(objDir))
                {
                    foreach (var gFile in Directory.EnumerateFiles(objDir, "*.GlobalUsings.g.cs", SearchOption.TopDirectoryOnly))
                    {
                        sources.Add(new RoslynSourceFile(gFile, File.ReadAllText(gFile), IsGenerated: true));
                        globalUsingsAdded = true;
                    }
                }
            }

            if (!globalUsingsAdded && meta.ImplicitUsings)
            {
                sources.Add(new RoslynSourceFile(
                    Path.Combine(projectDir, "obj", "__ImplicitUsings.g.cs"),
                    DefaultImplicitUsingsText,
                    IsGenerated: true));
            }

            result.Add(new RoslynSourceProject(
                meta.AssemblyName,
                meta.RootNamespace,
                fullProjPath,
                refNames,
                meta.Packages,
                sources,
                metadataRefs,
                Id: node.Id,
                ProjectReferenceIds: refIds));
        }

        return result;
    }

    private static IReadOnlyList<string> CollectMetadataReferences(
        string fullProjPath,
        string projectDir,
        string assemblyName,
        string[] configOrder,
        out string? matchedConfig)
    {
        var bySimpleName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var ctx = global::DotNetWorkspace.Core.DotNetWorkspace.ProjectContext.Load(
                fullProjPath,
                new ProjectContextLoadOptions(
                    EnsureRestore: false,
                    EnsureBuild: false,
                    MinimumPhase: ProjectContextPhase.ProjectFile));

            foreach (var refDll in ctx.ReferenceAssemblies)
            {
                if (!File.Exists(refDll))
                    continue;
                var simple = Path.GetFileNameWithoutExtension(refDll);
                if (!string.Equals(simple, assemblyName, StringComparison.OrdinalIgnoreCase))
                    bySimpleName.TryAdd(simple, refDll);
            }
        }
        catch
        {
            // Fallback below handles unrestored/synthetic trees.
        }

        matchedConfig = null;
        foreach (var cfg in configOrder)
        {
            var binDir = Path.Combine(projectDir, "bin", cfg, "net11.0");
            if (!Directory.Exists(binDir))
                continue;

            matchedConfig = cfg;
            foreach (var dll in Directory.EnumerateFiles(binDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                var simple = Path.GetFileNameWithoutExtension(dll);
                if (!string.Equals(simple, assemblyName, StringComparison.OrdinalIgnoreCase))
                    bySimpleName.TryAdd(simple, dll);
            }
            break;
        }

        return bySimpleName.Values.ToArray();
    }

    private static (string AssemblyName, string RootNamespace, bool ImplicitUsings, IReadOnlyList<string> Packages) ReadProjectMetadata(string projPath)
    {
        var defaultName = Path.GetFileNameWithoutExtension(projPath);
        if (!File.Exists(projPath))
            return (defaultName, defaultName, true, []);

        var doc = XDocument.Load(projPath);
        var assemblyName = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(assemblyName))
            assemblyName = defaultName;

        var rootNamespace = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootNamespace")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(rootNamespace))
            rootNamespace = assemblyName;

        var implicitUsingsRaw = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ImplicitUsings")?.Value.Trim();
        var implicitUsings = !string.Equals(implicitUsingsRaw, "disable", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(implicitUsingsRaw, "false", StringComparison.OrdinalIgnoreCase);

        var packages = doc.Descendants()
            .Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => e.Attribute("Include")?.Value?.Trim())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return (assemblyName, rootNamespace, implicitUsings, packages);
    }
}

public sealed class RoslynEngine : IArchitectureEngine
{
    private static readonly ConcurrentDictionary<string, MetadataReference> MetadataCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<IReadOnlyDictionary<string, MetadataReference>> RuntimeBclReferences =
        new(BuildRuntimeBclReferences);

    public string Name => "roslyn";

    public ObservedArchitecture Observe(IReadOnlyList<LayerDef> layers, ArchitectureEngineOptions options) =>
        Observe(layers, options, inlineProjects: null);

    public ObservedArchitecture Observe(
        IReadOnlyList<LayerDef> layers,
        ArchitectureEngineOptions options,
        IReadOnlyList<RoslynSourceProject>? inlineProjects)
    {
        var projects = inlineProjects is { Count: > 0 } ? inlineProjects : ResolveProjects(options);
        if (projects.Count == 0)
        {
            return new ObservedArchitecture(
                Name,
                0,
                0,
                new Dictionary<LayerId, ObservedLayerStats>(),
                [],
                new ObservedDependencyGraph(
                    new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase),
                    new Dictionary<string, IReadOnlySet<LayerId>>(StringComparer.OrdinalIgnoreCase)),
                [new ViolationWitness("discover", "No C# projects found for Roslyn analysis (pass --root or --solution).", FallbackLocation: "discover")]);
        }

        if (layers.Count > 64)
            throw new NotSupportedException($"RoslynEngine supports up to 64 layers (got {layers.Count}).");

        var effectiveRoot = EffectiveRoot(options);

        ulong internalMask = 0;
        ulong assemblyLayerMask = 0;
        ulong refLayerMask = 0;
        var hasNamespaceLayer = false;

        for (var i = 0; i < layers.Count; i++)
        {
            var bit = 1UL << i;
            if (layers[i].Kind is LayerKind.Assembly or LayerKind.Namespace)
                internalMask |= bit;
            if (layers[i].Kind == LayerKind.Assembly)
                assemblyLayerMask |= bit;
            if (layers[i].Kind is LayerKind.Assembly or LayerKind.External)
                refLayerMask |= bit;
            if (layers[i].Kind == LayerKind.Namespace)
                hasNamespaceLayer = true;
        }

        var compiled = CompileProjects(
            projects,
            effectiveRoot,
            shouldWalk: proj =>
            {
                if (hasNamespaceLayer)
                    return true;
                foreach (var idx in EnumerateBits(internalMask))
                {
                    if (MatchesAssemblyPatterns(proj.AssemblyName, layers[idx]))
                        return true;
                }
                return false;
            });

        var totalTypes = compiled.Sum(c => c.DeclaredTypes.Count);
        return BuildObservedArchitecture(
            Name,
            layers,
            internalMask,
            assemblyLayerMask,
            refLayerMask,
            compiled,
            totalTypes,
            effectiveRoot,
            options);
    }

    private static ObservedArchitecture BuildObservedArchitecture(
        string engineName,
        IReadOnlyList<LayerDef> layers,
        ulong internalMask,
        ulong assemblyLayerMask,
        ulong refLayerMask,
        IReadOnlyList<CompiledProject> compiled,
        int totalTypes,
        string? repoRoot,
        ArchitectureEngineOptions options)
    {
        var n = layers.Count;
        var targetLayerCache = new Dictionary<(string? Asm, string? Ns, string? Full, bool IsUsing), ulong>(TargetKeyComparer.OrdinalIgnoreCase);

        ulong MatchTargetMaskCached(string? asm, string? ns, string? full, bool isUsing)
        {
            var key = (asm, ns, full, isUsing);
            if (targetLayerCache.TryGetValue(key, out var cached))
                return cached;

            ulong mask = 0;
            for (var i = 0; i < n; i++)
            {
                if (MatchesTarget(asm, ns, full, isUsing, layers[i]))
                    mask |= 1UL << i;
            }

            targetLayerCache[key] = mask;
            return mask;
        }

        var layerProjectCounts = new int[n];
        var layerTypeCounts = new int[n];
        var edgeProjects = new HashSet<string>?[n, n];
        var edgeWitnesses = new List<ViolationWitness>?[n, n];
        var edgeWitnessSeen = new HashSet<(string Project, string Anchor, string Target)>?[n, n];
        var projWitnessCount = new Dictionary<(int From, int To), int>();

        var edgesByProject = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var layersByProject = new Dictionary<string, IReadOnlySet<LayerId>>(StringComparer.OrdinalIgnoreCase);

        foreach (var proj in compiled)
        {
            var projName = proj.Project.AssemblyName;
            ulong fromMask = 0;
            var layerSet = new HashSet<LayerId>();

            foreach (var fi in EnumerateBits(internalMask))
            {
                if (MatchesProject(proj, layers[fi]))
                {
                    fromMask |= 1UL << fi;
                    layerSet.Add(layers[fi].Id);
                    layerProjectCounts[fi]++;
                    layerTypeCounts[fi] += proj.DeclaredTypes.Count;
                }
            }

            layersByProject[projName] = layerSet;
            var depAdj = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            edgesByProject[projName] = depAdj;

            foreach (var pr in proj.Project.ProjectReferences)
            {
                if (!string.Equals(projName, pr, StringComparison.OrdinalIgnoreCase))
                    depAdj.Add(pr);
            }
            foreach (var dep in proj.Dependencies)
            {
                if (!string.IsNullOrWhiteSpace(dep.TargetAssembly)
                    && !string.Equals(projName, dep.TargetAssembly, StringComparison.OrdinalIgnoreCase))
                {
                    depAdj.Add(dep.TargetAssembly);
                }
            }

            if (fromMask == 0)
                continue;

            projWitnessCount.Clear();
            ulong diffAsmMask = 0;
            ulong sameAsmMask = 0;

            foreach (var pr in proj.Project.ProjectReferences)
            {
                var toMask = MatchTargetMaskCached(pr, null, null, false) & refLayerMask;
                if (toMask == 0)
                    continue;

                diffAsmMask |= toMask;
                var witness = BuildProjectXmlWitness(proj.Project.ProjectPath, projName, repoRoot, "ProjectReference", pr);
                RecordWitnesses(
                    fromMask,
                    toMask,
                    isSameAsm: false,
                    assemblyLayerMask,
                    witness,
                    options.MaxWitnessesPerProject,
                    options.MaxWitnessesPerEdge,
                    edgeWitnesses,
                    edgeWitnessSeen,
                    projWitnessCount);
            }

            foreach (var pkg in proj.Project.PackageReferences)
            {
                var toMask = MatchTargetMaskCached(pkg, pkg, pkg, false) & refLayerMask;
                if (toMask == 0)
                    continue;

                diffAsmMask |= toMask;
                var witness = BuildProjectXmlWitness(proj.Project.ProjectPath, projName, repoRoot, "PackageReference", pkg);
                RecordWitnesses(
                    fromMask,
                    toMask,
                    isSameAsm: false,
                    assemblyLayerMask,
                    witness,
                    options.MaxWitnessesPerProject,
                    options.MaxWitnessesPerEdge,
                    edgeWitnesses,
                    edgeWitnessSeen,
                    projWitnessCount);
            }

            foreach (var dep in proj.Dependencies)
            {
                var toMask = MatchTargetMaskCached(dep.TargetAssembly, dep.TargetNamespace, dep.TargetFullName, dep.IsUsingDirective);
                if (toMask == 0)
                    continue;

                var isSameAsm = string.Equals(dep.TargetAssembly, projName, StringComparison.OrdinalIgnoreCase);
                if (isSameAsm)
                    sameAsmMask |= toMask & ~assemblyLayerMask;
                else
                    diffAsmMask |= toMask;

                var witness = new ViolationWitness(projName, dep.Detail, CodeEditAnchor: dep.CodeEditSpec);
                RecordWitnesses(
                    fromMask,
                    toMask,
                    isSameAsm,
                    assemblyLayerMask,
                    witness,
                    options.MaxWitnessesPerProject,
                    options.MaxWitnessesPerEdge,
                    edgeWitnesses,
                    edgeWitnessSeen,
                    projWitnessCount);
            }

            foreach (var fi in EnumerateBits(fromMask))
            {
                var combinedTo = (diffAsmMask | sameAsmMask) & ~(1UL << fi);
                foreach (var ti in EnumerateBits(combinedTo))
                {
                    if ((assemblyLayerMask & (1UL << fi)) != 0
                        && (assemblyLayerMask & (1UL << ti)) != 0
                        && (diffAsmMask & (1UL << ti)) == 0)
                    {
                        continue;
                    }

                    (edgeProjects[fi, ti] ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(projName);
                }
            }
        }

        var layerStats = new Dictionary<LayerId, ObservedLayerStats>();
        for (var i = 0; i < n; i++)
        {
            if (layerProjectCounts[i] > 0 || layerTypeCounts[i] > 0)
                layerStats[layers[i].Id] = new ObservedLayerStats(layerProjectCounts[i], layerTypeCounts[i]);
        }

        var observedEdges = new List<ObservedLayerEdge>();
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                if (i == j)
                    continue;

                var projs = edgeProjects[i, j];
                if (projs is null || projs.Count == 0)
                    continue;

                var projectNames = projs.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToArray();
                var witnesses = edgeWitnesses[i, j]?.ToArray() ?? [];
                observedEdges.Add(new ObservedLayerEdge(layers[i].Id, layers[j].Id, projectNames, witnesses));
            }
        }

        return new ObservedArchitecture(
            engineName,
            compiled.Count,
            totalTypes,
            layerStats,
            observedEdges,
            new ObservedDependencyGraph(edgesByProject, layersByProject),
            []);
    }

    private static void RecordWitnesses(
        ulong fromMask,
        ulong toMask,
        bool isSameAsm,
        ulong assemblyLayerMask,
        ViolationWitness witness,
        int maxPerProject,
        int maxPerEdge,
        List<ViolationWitness>?[,] edgeWitnesses,
        HashSet<(string, string, string)>?[,] edgeWitnessSeen,
        Dictionary<(int From, int To), int> projWitnessCount)
    {
        foreach (var fi in EnumerateBits(fromMask))
        {
            var effectiveTo = toMask & ~(1UL << fi);
            if (isSameAsm && (assemblyLayerMask & (1UL << fi)) != 0)
                effectiveTo &= ~assemblyLayerMask;

            foreach (var ti in EnumerateBits(effectiveTo))
            {
                var samples = edgeWitnesses[fi, ti];
                if (samples is not null && samples.Count >= maxPerEdge)
                    continue;

                var qKey = (fi, ti);
                projWitnessCount.TryGetValue(qKey, out var used);
                if (used >= maxPerProject)
                    continue;

                samples ??= edgeWitnesses[fi, ti] = [];
                var seen = edgeWitnessSeen[fi, ti] ??= new HashSet<(string, string, string)>();
                if (seen.Add((witness.ProjectName, witness.FormatAnchor(), witness.TargetSymbol)))
                {
                    samples.Add(witness);
                    projWitnessCount[qKey] = used + 1;
                }
            }
        }
    }

    private static IEnumerable<int> EnumerateBits(ulong mask)
    {
        while (mask != 0)
        {
            var bitIndex = BitOperations.TrailingZeroCount(mask);
            yield return bitIndex;
            mask &= mask - 1;
        }
    }

    private static bool MatchesAssemblyPatterns(string asmName, LayerDef layer)
    {
        if (layer.Kind != LayerKind.Assembly)
            return false;
        foreach (var pat in layer.Patterns)
        {
            if (LayerMatcher.MatchesGlob(pat, asmName))
                return true;
        }
        return false;
    }

    private static string? EffectiveRoot(ArchitectureEngineOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.RepoRoot))
            return options.RepoRoot;
        if (!string.IsNullOrWhiteSpace(options.SolutionPath))
            return Path.GetDirectoryName(Path.GetFullPath(options.SolutionPath));
        return null;
    }

    private static IReadOnlyList<RoslynSourceProject> ResolveProjects(ArchitectureEngineOptions options) =>
        options.ProjectPaths is { Count: > 0 }
            ? RoslynSessionLoader.LoadProjects(options.ProjectPaths, options.Configuration)
            : RoslynSessionLoader.LoadFromSolutionOrRoot(options.SolutionPath, options.RepoRoot, options.Configuration);

    private sealed record CompiledProject(
        RoslynSourceProject Project,
        CSharpCompilation Compilation,
        IReadOnlyList<INamedTypeSymbol> DeclaredTypes,
        IReadOnlyList<SymbolDependency> Dependencies);

    private sealed record SymbolDependency(
        string? TargetAssembly,
        string? TargetNamespace,
        string? TargetFullName,
        bool IsUsingDirective,
        RelationSpec CodeEditSpec,
        string Detail);

    private static IReadOnlyList<CompiledProject> CompileProjects(
        IReadOnlyList<RoslynSourceProject> projects,
        string? repoRoot,
        Func<RoslynSourceProject, bool> shouldWalk)
    {
        var ordered = TopoSortProjects(projects);
        var builtByName = new Dictionary<string, CSharpCompilation>(StringComparer.OrdinalIgnoreCase);
        var compiled = new List<CompiledProject>(ordered.Count);
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        foreach (var proj in ordered)
        {
            var treeEntries = new List<(SyntaxTree Tree, bool IsGenerated)>(proj.Sources.Count);
            foreach (var src in proj.Sources)
            {
                var tree = CSharpSyntaxTree.ParseText(src.Text, parseOptions, path: src.Path);
                treeEntries.Add((tree, src.IsGenerated));
            }

            var refsByName = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);

            foreach (var (bclName, bclRef) in RuntimeBclReferences.Value)
                refsByName[bclName] = bclRef;

            foreach (var dllPath in proj.MetadataReferencePaths)
            {
                if (!File.Exists(dllPath))
                    continue;
                var simpleName = Path.GetFileNameWithoutExtension(dllPath);
                if (string.Equals(simpleName, proj.AssemblyName, StringComparison.OrdinalIgnoreCase))
                    continue;
                refsByName[simpleName] = MetadataCache.GetOrAdd(
                    Path.GetFullPath(dllPath),
                    static p => MetadataReference.CreateFromFile(p));
            }

            foreach (var refProjName in proj.ProjectReferences)
            {
                if (!refsByName.ContainsKey(refProjName) && builtByName.TryGetValue(refProjName, out var depComp))
                    refsByName[refProjName] = depComp.ToMetadataReference();
            }

            var compilation = CSharpCompilation.Create(
                assemblyName: proj.AssemblyName,
                syntaxTrees: treeEntries.Select(t => t.Tree),
                references: refsByName.Values,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            builtByName[proj.AssemblyName] = compilation;

            var declaredTypes = new List<INamedTypeSymbol>();
            CollectDeclaredTypes(compilation.Assembly.GlobalNamespace, declaredTypes);

            var deps = new List<SymbolDependency>();
            if (shouldWalk(proj))
            {
                var seen = new HashSet<(string RelPath, string Member, string Needle, string? Asm, string? FullName, bool IsUsing)>(
                    SymbolDepKeyComparer.OrdinalIgnoreCase);

                foreach (var (tree, isGenerated) in treeEntries)
                {
                    if (isGenerated)
                        continue;

                    var model = compilation.GetSemanticModel(tree);
                    var rawPath = string.IsNullOrEmpty(tree.FilePath) ? proj.AssemblyName : tree.FilePath;
                    var relPath = NormalizeAnchorFilePath(rawPath, repoRoot);

                    var walker = new DependencySyntaxWalker(model, relPath, deps, seen);
                    walker.Visit(tree.GetRoot());
                }
            }

            compiled.Add(new CompiledProject(proj, compilation, declaredTypes, deps));
        }

        return compiled;
    }

    private sealed class DependencySyntaxWalker(
        SemanticModel model,
        string relPath,
        List<SymbolDependency> deps,
        HashSet<(string RelPath, string Member, string Needle, string? Asm, string? FullName, bool IsUsing)> seen) : CSharpSyntaxWalker
    {
        private readonly DocumentRef _docRef = DocumentRef.NewFile(LogicalPath.Create(relPath));
        private readonly Stack<string> _memberStack = new();

        public override void VisitMethodDeclaration(MethodDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitMethodDeclaration(node));

        public override void VisitConstructorDeclaration(ConstructorDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitConstructorDeclaration(node));

        public override void VisitPropertyDeclaration(PropertyDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitPropertyDeclaration(node));

        public override void VisitFieldDeclaration(FieldDeclarationSyntax node) =>
            WithMember(node.Declaration.Variables.FirstOrDefault()?.Identifier.Text ?? "", () => base.VisitFieldDeclaration(node));

        public override void VisitClassDeclaration(ClassDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitClassDeclaration(node));

        public override void VisitRecordDeclaration(RecordDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitRecordDeclaration(node));

        public override void VisitStructDeclaration(StructDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitStructDeclaration(node));

        public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node) =>
            WithMember(node.Identifier.Text, () => base.VisitInterfaceDeclaration(node));

        public override void VisitUsingDirective(UsingDirectiveSyntax node)
        {
            if (node.Name is not null)
            {
                var info = model.GetSymbolInfo(node.Name);
                var sym = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                RecordSymbol(sym, node, isUsing: true, fallbackName: node.Name.ToString());
            }
            base.VisitUsingDirective(node);
        }

        public override void VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            var info = model.GetSymbolInfo(node);
            var sym = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
            if (sym is not null)
                RecordSymbol(sym, node, isUsing: false);
            base.VisitMemberAccessExpression(node);
        }

        public override void VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
        {
            var typeSym = model.GetTypeInfo(node).Type;
            if (typeSym is not null)
                RecordSymbol(typeSym, node, isUsing: false);
            base.VisitObjectCreationExpression(node);
        }

        public override void VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node)
        {
            var typeSym = model.GetTypeInfo(node).Type;
            if (typeSym is not null)
                RecordSymbol(typeSym, node, isUsing: false);
            base.VisitImplicitObjectCreationExpression(node);
        }

        public override void VisitIdentifierName(IdentifierNameSyntax node) => VisitTopTypeSyntax(node);
        public override void VisitGenericName(GenericNameSyntax node) { VisitTopTypeSyntax(node); base.VisitGenericName(node); }
        public override void VisitQualifiedName(QualifiedNameSyntax node) { VisitTopTypeSyntax(node); base.VisitQualifiedName(node); }

        private void VisitTopTypeSyntax(TypeSyntax ts)
        {
            if (ts.Parent is TypeSyntax or MemberAccessExpressionSyntax or UsingDirectiveSyntax or QualifiedCrefSyntax)
                return;

            var typeSym = model.GetTypeInfo(ts).Type ?? model.GetSymbolInfo(ts).Symbol as ITypeSymbol;
            if (typeSym is not null)
                RecordSymbol(typeSym, ts, isUsing: false);
        }

        private void WithMember(string memberName, Action visit)
        {
            var pushed = !string.IsNullOrWhiteSpace(memberName);
            if (pushed)
                _memberStack.Push(memberName);
            try { visit(); }
            finally { if (pushed) _memberStack.Pop(); }
        }

        private void RecordSymbol(ISymbol? symbol, Microsoft.CodeAnalysis.SyntaxNode node, bool isUsing, string? fallbackName = null)
        {
            var memberName = _memberStack.Count > 0 ? _memberStack.Peek() : "";
            var needle = SanitizeAnchorNeedle(node.ToString());
            var codeEditSpec = BuildCodeEditSpec(memberName, needle);

            if (symbol is ITypeSymbol typeSym)
            {
                foreach (var expanded in ExpandTypeSymbols(typeSym))
                {
                    if (expanded is IErrorTypeSymbol)
                    {
                        var errFull = expanded.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                            .Replace("global::", "", StringComparison.Ordinal);
                        var errNs = expanded.ContainingNamespace is { IsGlobalNamespace: false } eNs
                            ? eNs.ToDisplayString()
                            : null;
                        if (seen.Add((relPath, memberName, needle, null, errFull, isUsing)))
                            deps.Add(new SymbolDependency(null, errNs, errFull, isUsing, codeEditSpec, errFull));
                        continue;
                    }

                    if (expanded.SpecialType != SpecialType.None && expanded.ContainingNamespace?.ToDisplayString() != "System")
                        continue;

                    var asmName = expanded.ContainingAssembly?.Name;
                    var nsName = expanded.ContainingNamespace is { IsGlobalNamespace: false } ns
                        ? ns.ToDisplayString()
                        : null;
                    var fullName = expanded.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

                    if (seen.Add((relPath, memberName, needle, asmName, fullName, isUsing)))
                        deps.Add(new SymbolDependency(asmName, nsName, fullName, isUsing, codeEditSpec, fullName));
                }
                return;
            }

            if (symbol is INamespaceSymbol nsSym && !nsSym.IsGlobalNamespace)
            {
                var nsText = nsSym.ToDisplayString();
                if (seen.Add((relPath, memberName, needle, null, nsText, isUsing)))
                    deps.Add(new SymbolDependency(null, nsText, nsText, isUsing, codeEditSpec, nsText));
                return;
            }

            if (symbol is { ContainingType: not null } memberSym)
            {
                RecordSymbol(memberSym.ContainingType, node, isUsing);
                return;
            }

            if (!string.IsNullOrWhiteSpace(fallbackName) && seen.Add((relPath, memberName, needle, null, fallbackName, isUsing)))
                deps.Add(new SymbolDependency(null, fallbackName, fallbackName, isUsing, codeEditSpec, fallbackName));
        }

        private RelationSpec BuildCodeEditSpec(string memberName, string needle)
        {
            var container = CodeEditWireEncoding.appendEditorHints(
                ListModule.Empty<string>(),
                FSharpOption<string>.None,
                string.IsNullOrWhiteSpace(needle) ? FSharpOption<string>.None : FSharpOption<string>.Some(needle));

            var symbolRef = new SymbolRef(container, memberName, FSharpOption<int>.None);
            return RelationSpec.NewCodeEdit(CodeTarget.NewSymbol(_docRef, symbolRef));
        }
    }

    private static IReadOnlyList<RoslynSourceProject> TopoSortProjects(IReadOnlyList<RoslynSourceProject> projects)
    {
        var byId = projects.ToDictionary(p => p.EffectiveId);
        var byName = projects.ToDictionary(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<ProjectId, int>();
        var ordered = new List<RoslynSourceProject>(projects.Count);

        void Visit(RoslynSourceProject proj)
        {
            var pid = proj.EffectiveId;
            if (state.TryGetValue(pid, out var s) && s != 0)
                return;

            state[pid] = 1;
            if (proj.ProjectReferenceIds is { Count: > 0 })
            {
                foreach (var depId in proj.ProjectReferenceIds)
                {
                    if (byId.TryGetValue(depId, out var depProj) && !state.ContainsKey(depProj.EffectiveId))
                        Visit(depProj);
                }
            }
            else
            {
                foreach (var depName in proj.ProjectReferences)
                {
                    if (byName.TryGetValue(depName, out var depProj) && !state.ContainsKey(depProj.EffectiveId))
                        Visit(depProj);
                }
            }

            state[pid] = 2;
            ordered.Add(proj);
        }

        foreach (var p in projects)
        {
            if (!state.ContainsKey(p.EffectiveId))
                Visit(p);
        }

        return ordered;
    }

    private static IReadOnlyDictionary<string, MetadataReference> BuildRuntimeBclReferences()
    {
        var map = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (string.IsNullOrWhiteSpace(tpa))
        {
            var coreLoc = typeof(object).Assembly.Location;
            map[Path.GetFileNameWithoutExtension(coreLoc)] = MetadataReference.CreateFromFile(coreLoc);
            return map;
        }

        var coreDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
        foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var fileName = Path.GetFileName(path);
            var simpleName = Path.GetFileNameWithoutExtension(path);

            var isRuntimeDir = coreDir is not null
                && string.Equals(Path.GetDirectoryName(path), coreDir, StringComparison.OrdinalIgnoreCase);
            var isStdName = fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(simpleName, "mscorlib", StringComparison.OrdinalIgnoreCase)
                || string.Equals(simpleName, "netstandard", StringComparison.OrdinalIgnoreCase)
                || string.Equals(simpleName, "Microsoft.CSharp", StringComparison.OrdinalIgnoreCase);

            if (isRuntimeDir && isStdName && File.Exists(path))
                map.TryAdd(simpleName, MetadataCache.GetOrAdd(path, static p => MetadataReference.CreateFromFile(p)));
        }

        return map;
    }

    private static void CollectDeclaredTypes(INamespaceSymbol ns, List<INamedTypeSymbol> sink)
    {
        foreach (var t in ns.GetTypeMembers())
        {
            sink.Add(t);
            CollectNestedTypes(t, sink);
        }

        foreach (var child in ns.GetNamespaceMembers())
            CollectDeclaredTypes(child, sink);
    }

    private static void CollectNestedTypes(INamedTypeSymbol type, List<INamedTypeSymbol> sink)
    {
        foreach (var nested in type.GetTypeMembers())
        {
            sink.Add(nested);
            CollectNestedTypes(nested, sink);
        }
    }

    private static ViolationWitness BuildProjectXmlWitness(
        string? projectPath,
        string fallbackName,
        string? repoRoot,
        string element,
        string item)
    {
        var rawPath = string.IsNullOrWhiteSpace(projectPath) ? fallbackName : projectPath;
        var relPath = NormalizeAnchorFilePath(rawPath, repoRoot);
        var fallback = $"[Kind:CodeEdit; File:{relPath}; Element:{element}; Text:{SanitizeAnchorNeedle(item)}]";
        return new ViolationWitness(fallbackName, item, FallbackLocation: fallback);
    }

    private static string NormalizeAnchorFilePath(string rawPath, string? repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            try
            {
                var fullRoot = Path.GetFullPath(repoRoot);
                var fullFile = Path.GetFullPath(rawPath);
                if (fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    return Path.GetRelativePath(fullRoot, fullFile).Replace('\\', '/');
            }
            catch
            {
                // Ignore synthetic non-filesystem paths (e.g. inline tests).
            }
        }

        return rawPath.Replace('\\', '/');
    }

    private static string SanitizeAnchorNeedle(string raw)
    {
        var sanitized = RelationWireBoundary.SanitizeTextNeedle(raw);
        var bracketIdx = sanitized.IndexOfAny(['[', ']']);
        if (bracketIdx > 0)
            sanitized = sanitized[..bracketIdx];
        else if (bracketIdx == 0)
            sanitized = sanitized.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);

        if (sanitized.Length > 64)
            sanitized = sanitized[..64];

        return sanitized.Trim();
    }

    private static IEnumerable<ITypeSymbol> ExpandTypeSymbols(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol arr:
                foreach (var inner in ExpandTypeSymbols(arr.ElementType))
                    yield return inner;
                yield break;
            case IPointerTypeSymbol ptr:
                foreach (var inner in ExpandTypeSymbols(ptr.PointedAtType))
                    yield return inner;
                yield break;
            case INamedTypeSymbol named:
                yield return named;
                foreach (var arg in named.TypeArguments)
                {
                    foreach (var inner in ExpandTypeSymbols(arg))
                        yield return inner;
                }
                yield break;
            default:
                yield return type;
                yield break;
        }
    }

    private static bool MatchesProject(CompiledProject proj, LayerDef layer)
    {
        foreach (var pat in layer.Patterns)
        {
            switch (layer.Kind)
            {
                case LayerKind.Assembly:
                    if (LayerMatcher.MatchesGlob(pat, proj.Project.AssemblyName))
                        return true;
                    break;
                case LayerKind.Namespace:
                    if (LayerMatcher.MatchesNamespaceOrGlob(pat, proj.Project.RootNamespace))
                        return true;
                    if (proj.DeclaredTypes.Any(t =>
                        t.ContainingNamespace is { IsGlobalNamespace: false } ns
                        && LayerMatcher.MatchesNamespaceOrGlob(pat, ns.ToDisplayString())))
                    {
                        return true;
                    }
                    break;
            }
        }

        return false;
    }

    private static bool MatchesTarget(
        string? targetAssembly,
        string? targetNamespace,
        string? targetFullName,
        bool isUsingDirective,
        LayerDef layer)
    {
        foreach (var pat in layer.Patterns)
        {
            switch (layer.Kind)
            {
                case LayerKind.Assembly:
                    if (!string.IsNullOrEmpty(targetAssembly) && LayerMatcher.MatchesGlob(pat, targetAssembly))
                        return true;
                    break;
                case LayerKind.Namespace:
                case LayerKind.External:
                    if (!string.IsNullOrEmpty(targetNamespace) && LayerMatcher.MatchesNamespaceOrGlob(pat, targetNamespace))
                        return true;
                    if (!string.IsNullOrEmpty(targetAssembly) && LayerMatcher.MatchesGlob(pat, targetAssembly))
                        return true;
                    break;
                case LayerKind.Api:
                    if (!isUsingDirective
                        && !string.IsNullOrEmpty(targetFullName)
                        && LayerMatcher.MatchesNamespaceOrGlob(pat, targetFullName))
                    {
                        return true;
                    }
                    break;
            }
        }

        return false;
    }

    private sealed class TargetKeyComparer : IEqualityComparer<(string? Asm, string? Ns, string? Full, bool IsUsing)>
    {
        public static readonly TargetKeyComparer OrdinalIgnoreCase = new();

        public bool Equals((string? Asm, string? Ns, string? Full, bool IsUsing) x, (string? Asm, string? Ns, string? Full, bool IsUsing) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Asm, y.Asm)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Ns, y.Ns)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Full, y.Full)
            && x.IsUsing == y.IsUsing;

        public int GetHashCode((string? Asm, string? Ns, string? Full, bool IsUsing) obj) =>
            HashCode.Combine(
                obj.Asm is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Asm),
                obj.Ns is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Ns),
                obj.Full is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Full),
                obj.IsUsing);
    }

    private sealed class SymbolDepKeyComparer : IEqualityComparer<(string RelPath, string Member, string Needle, string? Asm, string? FullName, bool IsUsing)>
    {
        public static readonly SymbolDepKeyComparer OrdinalIgnoreCase = new();

        public bool Equals(
            (string RelPath, string Member, string Needle, string? Asm, string? FullName, bool IsUsing) x,
            (string RelPath, string Member, string Needle, string? Asm, string? FullName, bool IsUsing) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.RelPath, y.RelPath)
            && StringComparer.Ordinal.Equals(x.Member, y.Member)
            && StringComparer.Ordinal.Equals(x.Needle, y.Needle)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Asm, y.Asm)
            && StringComparer.OrdinalIgnoreCase.Equals(x.FullName, y.FullName)
            && x.IsUsing == y.IsUsing;

        public int GetHashCode((string RelPath, string Member, string Needle, string? Asm, string? FullName, bool IsUsing) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.RelPath),
                StringComparer.Ordinal.GetHashCode(obj.Member),
                StringComparer.Ordinal.GetHashCode(obj.Needle),
                obj.Asm is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Asm),
                obj.FullName is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FullName),
                obj.IsUsing);
    }
}

