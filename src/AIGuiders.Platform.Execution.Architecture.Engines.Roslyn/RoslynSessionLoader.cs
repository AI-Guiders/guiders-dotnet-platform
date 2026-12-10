using System.Xml.Linq;
using AIGuiders.Platform.Execution.Ide.Session;
using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Ide.Session;
using DotNetWorkspace.Core;
using Microsoft.FSharp.Collections;
using GdlDotNet = AIGuiders.Platform.Modeling.Ide.Session.DotNetLanguage;

namespace AIGuiders.Platform.Execution.Architecture.Engines.Roslyn;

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
