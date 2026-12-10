using System.Collections.Concurrent;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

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
    IReadOnlyList<string> MetadataReferencePaths);

public static class RoslynProjectDiscovery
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

    public static IReadOnlyList<RoslynSourceProject> DiscoverFromRepoRoot(string repoRoot, string? preferredConfig = null)
    {
        if (!Directory.Exists(repoRoot))
            throw new DirectoryNotFoundException($"Repository root not found: '{repoRoot}'.");

        var srcRoot = Path.Combine(repoRoot, "src");
        var searchRoot = Directory.Exists(srcRoot) ? srcRoot : repoRoot;

        var projectPaths = Directory.EnumerateDirectories(searchRoot)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .Select(dir =>
            {
                var name = Path.GetFileName(dir);
                return Path.Combine(dir, name + ".csproj");
            })
            .Where(File.Exists)
            .ToArray();

        return LoadProjects(projectPaths, preferredConfig);
    }

    public static IReadOnlyList<RoslynSourceProject> LoadProjects(
        IReadOnlyList<string> projectPaths,
        string? preferredConfig = null)
    {
        var configOrder = string.IsNullOrWhiteSpace(preferredConfig)
            ? new[] { "Debug", "Release" }
            : [preferredConfig, string.Equals(preferredConfig, "Release", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Release"];

        var result = new List<RoslynSourceProject>(projectPaths.Count);
        foreach (var csprojPath in projectPaths)
        {
            if (File.Exists(csprojPath))
                result.Add(LoadSingleProject(csprojPath, configOrder));
        }

        return result;
    }

    private static RoslynSourceProject LoadSingleProject(string csprojPath, string[] configOrder)
    {
        var fullCsprojPath = Path.GetFullPath(csprojPath);
        var projectDir = Path.GetDirectoryName(fullCsprojPath)!;
        var defaultName = Path.GetFileNameWithoutExtension(fullCsprojPath);

        var doc = XDocument.Load(fullCsprojPath);
        var assemblyName = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(assemblyName))
            assemblyName = defaultName;

        var rootNamespace = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootNamespace")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(rootNamespace))
            rootNamespace = assemblyName;

        var implicitUsingsRaw = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ImplicitUsings")?.Value.Trim();
        var implicitUsingsEnabled = !string.Equals(implicitUsingsRaw, "disable", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(implicitUsingsRaw, "false", StringComparison.OrdinalIgnoreCase);

        var projectRefs = new List<string>();
        foreach (var pr in doc.Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
        {
            var inc = pr.Attribute("Include")?.Value;
            if (string.IsNullOrWhiteSpace(inc))
                continue;

            var normalized = inc.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var refName = Path.GetFileNameWithoutExtension(normalized);
            if (!string.IsNullOrWhiteSpace(refName))
                projectRefs.Add(refName);
        }

        var packageRefs = new List<string>();
        foreach (var pkg in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
        {
            var inc = pkg.Attribute("Include")?.Value;
            if (!string.IsNullOrWhiteSpace(inc))
                packageRefs.Add(inc.Trim());
        }

        var csFiles = Directory.EnumerateFiles(projectDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !IsInBuildArtifactDirectory(projectDir, p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new RoslynSourceFile(p, File.ReadAllText(p), IsGenerated: false))
            .ToList();

        string? matchedConfig = null;
        var metadataRefs = new List<string>();

        foreach (var cfg in configOrder)
        {
            var binDir = Path.Combine(projectDir, "bin", cfg, "net11.0");
            if (Directory.Exists(binDir))
            {
                matchedConfig = cfg;
                foreach (var dll in Directory.EnumerateFiles(binDir, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    if (!string.Equals(Path.GetFileNameWithoutExtension(dll), assemblyName, StringComparison.OrdinalIgnoreCase))
                        metadataRefs.Add(dll);
                }
                break;
            }
        }

        var globalUsingsAdded = false;
        if (matchedConfig is not null)
        {
            var objDir = Path.Combine(projectDir, "obj", matchedConfig, "net11.0");
            if (Directory.Exists(objDir))
            {
                foreach (var gFile in Directory.EnumerateFiles(objDir, "*.GlobalUsings.g.cs", SearchOption.TopDirectoryOnly))
                {
                    csFiles.Add(new RoslynSourceFile(gFile, File.ReadAllText(gFile), IsGenerated: true));
                    globalUsingsAdded = true;
                }
            }
        }

        if (!globalUsingsAdded && implicitUsingsEnabled)
        {
            csFiles.Add(new RoslynSourceFile(
                Path.Combine(projectDir, "obj", "__ImplicitUsings.g.cs"),
                DefaultImplicitUsingsText,
                IsGenerated: true));
        }

        return new RoslynSourceProject(
            assemblyName,
            rootNamespace,
            fullCsprojPath,
            projectRefs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            packageRefs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            csFiles,
            metadataRefs);
    }

    private static bool IsInBuildArtifactDirectory(string projectRoot, string filePath)
    {
        var rel = Path.GetRelativePath(projectRoot, filePath);
        var parts = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (string.Equals(part, "bin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(part, "obj", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed class RoslynEngine : IArchitectureEngine
{
    private static readonly ConcurrentDictionary<string, MetadataReference> MetadataCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<IReadOnlyDictionary<string, MetadataReference>> RuntimeBclReferences =
        new(BuildRuntimeBclReferences);

    public string Name => "roslyn";

    public EngineReport Verify(ArchitectureSpec spec, ArchitectureEngineOptions options)
    {
        IReadOnlyList<RoslynSourceProject> projects =
            options.InlineProjects is { Count: > 0 }
                ? options.InlineProjects
                : options.ProjectPaths is { Count: > 0 }
                    ? RoslynProjectDiscovery.LoadProjects(options.ProjectPaths, options.Configuration)
                    : !string.IsNullOrWhiteSpace(options.RepoRoot)
                        ? RoslynProjectDiscovery.DiscoverFromRepoRoot(options.RepoRoot, options.Configuration)
                        : [];

        if (projects.Count == 0)
        {
            return new EngineReport(
                Name,
                0,
                0,
                [new ArchCheckResult("discover", null, null, false, false, "No C# projects found for Roslyn analysis (pass --root or project paths).", null, [])]);
        }

        var compiled = CompileProjects(projects);
        var totalTypes = compiled.Sum(c => c.DeclaredTypes.Count);

        var layersById = spec.Layers.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
        var results = new List<ArchCheckResult>();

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

            results.Add(EvaluateNotDependOn(compiled, fromLayer, toLayer, forbid.DocComment, "forbid"));
        }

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

                    results.Add(EvaluateNotDependOn(compiled, fromLayer, toLayer, null, "strict_allow"));
                }
            }
        }

        if (spec.NoCycles.Count > 0)
        {
            results.AddRange(EvaluateProjectCycles(compiled, layersById, spec.NoCycles));
        }

        return new EngineReport(Name, compiled.Count, totalTypes, results);
    }

    private sealed record CompiledProject(
        RoslynSourceProject Project,
        CSharpCompilation Compilation,
        IReadOnlyList<(SyntaxTree Tree, SemanticModel Model, bool IsGenerated)> Trees,
        IReadOnlyList<INamedTypeSymbol> DeclaredTypes,
        IReadOnlyList<SymbolDependency> Dependencies);

    private sealed record SymbolDependency(
        string? TargetAssembly,
        string? TargetNamespace,
        string? TargetFullName,
        bool IsUsingDirective,
        string DisplayLocation,
        string Detail);

    private static IReadOnlyList<CompiledProject> CompileProjects(IReadOnlyList<RoslynSourceProject> projects)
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

            var modelEntries = treeEntries
                .Select(t => (t.Tree, compilation.GetSemanticModel(t.Tree), t.IsGenerated))
                .ToArray();

            var declaredTypes = new List<INamedTypeSymbol>();
            CollectDeclaredTypes(compilation.Assembly.GlobalNamespace, declaredTypes);

            var deps = ExtractDependencies(proj, compilation, modelEntries);
            compiled.Add(new CompiledProject(proj, compilation, modelEntries, declaredTypes, deps));
        }

        return compiled;
    }

    private static IReadOnlyList<RoslynSourceProject> TopoSortProjects(IReadOnlyList<RoslynSourceProject> projects)
    {
        var byName = projects.ToDictionary(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<RoslynSourceProject>(projects.Count);

        void Visit(RoslynSourceProject proj)
        {
            if (state.TryGetValue(proj.AssemblyName, out var s))
            {
                if (s != 0)
                    return;
            }

            state[proj.AssemblyName] = 1;
            foreach (var dep in proj.ProjectReferences)
            {
                if (byName.TryGetValue(dep, out var depProj))
                {
                    if (!state.ContainsKey(depProj.AssemblyName))
                        Visit(depProj);
                }
            }

            state[proj.AssemblyName] = 2;
            ordered.Add(proj);
        }

        foreach (var p in projects)
        {
            if (!state.ContainsKey(p.AssemblyName))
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

            // Include only shared runtime BCL assemblies (skip tool-local packages such as ArchUnitNET / Roslyn itself).
            var isRuntimeDir = coreDir is not null
                && string.Equals(Path.GetDirectoryName(path), coreDir, StringComparison.OrdinalIgnoreCase);
            var isStdName = fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(simpleName, "mscorlib", StringComparison.OrdinalIgnoreCase)
                || string.Equals(simpleName, "netstandard", StringComparison.OrdinalIgnoreCase)
                || string.Equals(simpleName, "Microsoft.CSharp", StringComparison.OrdinalIgnoreCase);

            if (isRuntimeDir && isStdName && File.Exists(path))
            {
                map.TryAdd(simpleName, MetadataCache.GetOrAdd(path, static p => MetadataReference.CreateFromFile(p)));
            }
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

    private static IReadOnlyList<SymbolDependency> ExtractDependencies(
        RoslynSourceProject proj,
        CSharpCompilation compilation,
        (SyntaxTree Tree, SemanticModel Model, bool IsGenerated)[] trees)
    {
        var deps = new List<SymbolDependency>();
        var seen = new HashSet<(string Loc, string? Asm, string? FullName, bool IsUsing)>(StringComparerTupleComparer.OrdinalIgnoreCase);

        void AddSymbol(ISymbol? symbol, Location loc, bool isUsing, string? fallbackName = null)
        {
            var lineSpan = loc.GetLineSpan();
            var line = lineSpan.StartLinePosition.Line + 1;
            var col = lineSpan.StartLinePosition.Character + 1;
            var filePath = string.IsNullOrEmpty(lineSpan.Path) ? proj.AssemblyName : lineSpan.Path;
            var displayLoc = $"{filePath}({line},{col})";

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
                        if (seen.Add((displayLoc, null, errFull, isUsing)))
                            deps.Add(new SymbolDependency(null, errNs, errFull, isUsing, displayLoc, errFull));
                        continue;
                    }

                    if (expanded.SpecialType != SpecialType.None && expanded.ContainingNamespace?.ToDisplayString() != "System")
                        continue;

                    var asmName = expanded.ContainingAssembly?.Name;
                    var nsName = expanded.ContainingNamespace is { IsGlobalNamespace: false } ns
                        ? ns.ToDisplayString()
                        : null;
                    var fullName = expanded.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

                    if (seen.Add((displayLoc, asmName, fullName, isUsing)))
                        deps.Add(new SymbolDependency(asmName, nsName, fullName, isUsing, displayLoc, fullName));
                }
                return;
            }

            if (symbol is INamespaceSymbol nsSym && !nsSym.IsGlobalNamespace)
            {
                var nsText = nsSym.ToDisplayString();
                if (seen.Add((displayLoc, null, nsText, isUsing)))
                    deps.Add(new SymbolDependency(null, nsText, nsText, isUsing, displayLoc, nsText));
                return;
            }

            if (symbol is { ContainingType: not null } memberSym)
            {
                AddSymbol(memberSym.ContainingType, loc, isUsing);
                return;
            }

            if (!string.IsNullOrWhiteSpace(fallbackName) && seen.Add((displayLoc, null, fallbackName, isUsing)))
                deps.Add(new SymbolDependency(null, fallbackName, fallbackName, isUsing, displayLoc, fallbackName));
        }

        foreach (var (tree, model, isGenerated) in trees)
        {
            if (isGenerated)
                continue;

            var root = tree.GetRoot();

            foreach (var u in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                if (u.Name is null)
                    continue;
                var info = model.GetSymbolInfo(u.Name);
                var sym = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                AddSymbol(sym, u.Name.GetLocation(), isUsing: true, fallbackName: u.Name.ToString());
            }

            foreach (var ma in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                var info = model.GetSymbolInfo(ma);
                var sym = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                if (sym is not null)
                    AddSymbol(sym, ma.GetLocation(), isUsing: false);
            }

            foreach (var oc in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                var typeSym = model.GetTypeInfo(oc).Type;
                if (typeSym is not null)
                    AddSymbol(typeSym, oc.GetLocation(), isUsing: false);
            }

            foreach (var ts in root.DescendantNodes().OfType<TypeSyntax>())
            {
                if (ts.Parent is TypeSyntax or MemberAccessExpressionSyntax or UsingDirectiveSyntax or QualifiedCrefSyntax)
                    continue;

                var typeSym = model.GetTypeInfo(ts).Type ?? model.GetSymbolInfo(ts).Symbol as ITypeSymbol;
                if (typeSym is not null)
                    AddSymbol(typeSym, ts.GetLocation(), isUsing: false);
            }
        }

        return deps;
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

    private static ArchCheckResult EvaluateNotDependOn(
        IReadOnlyList<CompiledProject> compiled,
        LayerDef fromLayer,
        LayerDef toLayer,
        string? docComment,
        string kindLabel)
    {
        var ruleId = $"{kindLabel} {fromLayer.Id} -> {toLayer.Id}";
        var fromProjects = compiled.Where(c => MatchesProject(c, fromLayer)).ToArray();

        if (fromProjects.Length == 0)
        {
            return new ArchCheckResult(
                ruleId,
                fromLayer.Id,
                toLayer.Id,
                true,
                true,
                $"Skipped '{ruleId}': layer '{fromLayer.Id}' matched 0 C# projects.",
                docComment,
                []);
        }

        var violations = new List<string>();
        var totalTypesChecked = fromProjects.Sum(p => p.DeclaredTypes.Count);

        foreach (var proj in fromProjects)
        {
            var projName = proj.Project.AssemblyName;

            if (toLayer.Kind is LayerKind.Assembly or LayerKind.External)
            {
                foreach (var pr in proj.Project.ProjectReferences)
                {
                    if (MatchesTarget(pr, null, null, isUsingDirective: false, toLayer))
                    {
                        var srcFile = proj.Project.ProjectPath ?? projName;
                        violations.Add($"{srcFile}: ProjectReference -> {pr}");
                    }
                }

                foreach (var pkg in proj.Project.PackageReferences)
                {
                    if (MatchesTarget(pkg, pkg, pkg, isUsingDirective: false, toLayer))
                    {
                        var srcFile = proj.Project.ProjectPath ?? projName;
                        violations.Add($"{srcFile}: PackageReference -> {pkg}");
                    }
                }
            }

            foreach (var dep in proj.Dependencies)
            {
                // Skip self-assembly dependencies when rule is between distinct assembly layers.
                if (fromLayer.Kind == LayerKind.Assembly
                    && toLayer.Kind == LayerKind.Assembly
                    && string.Equals(dep.TargetAssembly, projName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (MatchesTarget(dep.TargetAssembly, dep.TargetNamespace, dep.TargetFullName, dep.IsUsingDirective, toLayer))
                {
                    violations.Add($"{dep.DisplayLocation}: {projName} depends on {dep.Detail}");
                }
            }
        }

        var distinctViolations = violations.Distinct(StringComparer.Ordinal).Take(25).ToArray();
        if (distinctViolations.Length == 0)
        {
            return new ArchCheckResult(
                ruleId,
                fromLayer.Id,
                toLayer.Id,
                true,
                false,
                $"PASS {ruleId} ({fromProjects.Length} projects, {totalTypesChecked} types checked)",
                docComment,
                []);
        }

        return new ArchCheckResult(
            ruleId,
            fromLayer.Id,
            toLayer.Id,
            false,
            false,
            $"FAIL {ruleId} ({distinctViolations.Length} violations)",
            docComment,
            distinctViolations);
    }

    private static IEnumerable<ArchCheckResult> EvaluateProjectCycles(
        IReadOnlyList<CompiledProject> compiled,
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

        var scopedProjects = compiled
            .Where(c => scopedLayers.Any(l => MatchesProject(c, l)))
            .ToArray();

        var assemblyNames = scopedProjects
            .Select(p => p.Project.AssemblyName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var edges = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var asm in assemblyNames)
            edges[asm] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in scopedProjects)
        {
            var adj = edges[p.Project.AssemblyName];
            foreach (var pr in p.Project.ProjectReferences)
            {
                if (!string.Equals(p.Project.AssemblyName, pr, StringComparison.OrdinalIgnoreCase)
                    && assemblyNames.Contains(pr))
                {
                    adj.Add(pr);
                }
            }

            foreach (var dep in p.Dependencies)
            {
                if (!string.IsNullOrWhiteSpace(dep.TargetAssembly)
                    && !string.Equals(p.Project.AssemblyName, dep.TargetAssembly, StringComparison.OrdinalIgnoreCase)
                    && assemblyNames.Contains(dep.TargetAssembly))
                {
                    adj.Add(dep.TargetAssembly);
                }
            }
        }

        var cycles = ArchUnitNetEngine.FindCycles(edges);
        if (cycles.Count == 0)
        {
            yield return new ArchCheckResult(
                "no_cycles",
                null,
                null,
                true,
                false,
                $"PASS no_cycles ({assemblyNames.Count} C# projects checked)",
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

    private static bool MatchesProject(CompiledProject proj, LayerDef layer)
    {
        foreach (var pat in layer.Patterns)
        {
            switch (layer.Kind)
            {
                case LayerKind.Assembly:
                    if (ArchUnitNetEngine.MatchesGlob(pat, proj.Project.AssemblyName))
                        return true;
                    break;
                case LayerKind.Namespace:
                    if (ArchUnitNetEngine.MatchesNamespaceOrGlob(pat, proj.Project.RootNamespace))
                        return true;
                    if (proj.DeclaredTypes.Any(t =>
                        t.ContainingNamespace is { IsGlobalNamespace: false } ns
                        && ArchUnitNetEngine.MatchesNamespaceOrGlob(pat, ns.ToDisplayString())))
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
                    if (!string.IsNullOrEmpty(targetAssembly) && ArchUnitNetEngine.MatchesGlob(pat, targetAssembly))
                        return true;
                    break;
                case LayerKind.Namespace:
                case LayerKind.External:
                    if (!string.IsNullOrEmpty(targetNamespace) && ArchUnitNetEngine.MatchesNamespaceOrGlob(pat, targetNamespace))
                        return true;
                    if (!string.IsNullOrEmpty(targetAssembly) && ArchUnitNetEngine.MatchesGlob(pat, targetAssembly))
                        return true;
                    break;
                case LayerKind.Api:
                    if (!isUsingDirective
                        && !string.IsNullOrEmpty(targetFullName)
                        && ArchUnitNetEngine.MatchesNamespaceOrGlob(pat, targetFullName))
                    {
                        return true;
                    }
                    break;
            }
        }

        return false;
    }

    private sealed class StringComparerTupleComparer : IEqualityComparer<(string Loc, string? Asm, string? FullName, bool IsUsing)>
    {
        public static readonly StringComparerTupleComparer OrdinalIgnoreCase = new();

        public bool Equals((string Loc, string? Asm, string? FullName, bool IsUsing) x, (string Loc, string? Asm, string? FullName, bool IsUsing) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Loc, y.Loc)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Asm, y.Asm)
            && StringComparer.OrdinalIgnoreCase.Equals(x.FullName, y.FullName)
            && x.IsUsing == y.IsUsing;

        public int GetHashCode((string Loc, string? Asm, string? FullName, bool IsUsing) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Loc),
                obj.Asm is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Asm),
                obj.FullName is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FullName),
                obj.IsUsing);
    }
}
