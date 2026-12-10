using AIGuiders.Platform.Execution.Architecture;
using AIGuiders.Platform.Execution.Ide.Session;
using AIGuiders.Platform.Modeling.Ide.Session;
using AIGuiders.Platform.Modeling.Language.Parse.Core;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Tools.ArchitectureOracle.DataAcquisition;

public sealed class DiskLanguageWorkspaceSource : ILanguageWorkspaceSource
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public FSharpOption<string> TryReadText(string path) =>
        File.Exists(path) ? FSharpOption<string>.Some(File.ReadAllText(path)) : FSharpOption<string>.None;

    public string[] EnumerateFiles(string directory, string pattern, bool recursive) =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            : [];
}

public sealed class DotNetSlnxTopologySource : ISolutionTopologySource
{
    public SolutionTopologySnapshot Load(string slnxPath)
    {
        var fullSlnx = Path.GetFullPath(slnxPath);
        var slnxDir = Path.GetDirectoryName(fullSlnx)!;
        var graph = DotNetSlnxGraphSources.Load(fullSlnx);

        var items = graph.Projects
            .Select(p =>
            {
                var abs = Path.GetFullPath(p.AbsolutePath);
                var rel = Path.GetRelativePath(slnxDir, abs).Replace('\\', '/');
                return new ReverseProjectItem(Path.GetFileNameWithoutExtension(abs), rel);
            })
            .ToArray();

        var nameById = graph.Projects.ToDictionary(
            p => p.Id,
            p => Path.GetFileNameWithoutExtension(p.AbsolutePath));

        var edges = new List<ReverseProjectEdge>();
        foreach (var rel in SolutionGraphModule.projectRefEdges(graph))
        {
            if (rel.From is GraphNodeRef.SessionProject fromNode
                && rel.To is GraphNodeRef.SessionProject toNode
                && nameById.TryGetValue(fromNode.Item, out var fromName)
                && nameById.TryGetValue(toNode.Item, out var toName))
            {
                edges.Add(new ReverseProjectEdge(fromName, toName));
            }
        }

        return new SolutionTopologySnapshot(items, edges);
    }
}
