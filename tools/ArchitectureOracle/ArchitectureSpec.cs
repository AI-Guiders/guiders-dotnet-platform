using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Language.Parse;
using AIGuiders.Platform.Modeling.Language.Parse.Core;
using AIGuiders.Platform.Modeling.Language.Parse.Document;
using AIGuiders.Platform.Modeling.Language.Parse.Lexing;
using AIGuiders.Platform.Modeling.Language.Parse.Project;
using AIGuiders.Platform.Modeling.Language.Parse.Syntax;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

public enum LayerKind
{
    Assembly,
    Namespace,
    External,
    Api,
}

public sealed record LayerDef(string Id, LayerKind Kind, string[] Patterns);

public enum ArchEdgeKind
{
    Allow,
    Forbid,
}

public sealed record ArchEdgeRule(string From, string To, ArchEdgeKind Kind, string? DocComment);

public sealed record ArchitectureSpec(
    string Name,
    string? Namespace,
    IReadOnlyList<LayerDef> Layers,
    IReadOnlyList<ArchEdgeRule> AllowRules,
    IReadOnlyList<ArchEdgeRule> ForbidRules,
    bool StrictAllow,
    IReadOnlyList<string> NoCycles,
    IReadOnlyList<CompiledUnitDiagnostic> Diagnostics)
{
    public bool HasErrors =>
        Diagnostics.Any(d => d.Diagnostic.Severity == LanguageDiagnosticSeverity.Error);
}

public static class ArchitectureSpecLoader
{
    public static string DefaultLanguagePath =>
        Path.Combine(AppContext.BaseDirectory, "specs", "architecture.lang");

    public static LanguageAlphabet LoadLanguage(string? languagePath = null)
    {
        var path = string.IsNullOrWhiteSpace(languagePath) ? DefaultLanguagePath : languagePath;
        if (!File.Exists(path))
            throw new FileNotFoundException($"Architecture language definition not found: '{path}'.", path);

        return LanguageDefinition.parse(File.ReadAllText(path));
    }

    public static ArchitectureSpec LoadFile(string specPath, string? languagePath = null)
    {
        if (!File.Exists(specPath))
            throw new FileNotFoundException($"Architecture spec not found: '{specPath}'.", specPath);

        var alphabet = LoadLanguage(languagePath);
        var text = File.ReadAllText(specPath);
        var defaultOpts = LanguageCompileOptionsModule.defaultFor(alphabet);
        var opts = new LanguageCompileOptions(false, defaultOpts.ProjectOptions, defaultOpts.Grammars);

        var result = LanguageCompiler.compileInMemory(
            alphabet,
            UnitProjectorRegistryModule.core,
            opts,
            [Tuple.Create(specPath, text)]);

        return FromCompilation(result, Path.GetFileNameWithoutExtension(specPath));
    }

    private static T? UnwrapOption<T>(FSharpOption<T>? opt) where T : class =>
        opt is not null && FSharpOption<T>.get_IsSome(opt) ? opt.Value : null;

    public static ArchitectureSpec FromCompilation(CompilationResult result, string fallbackName = "architecture")
    {
        var unit = result.Units.FirstOrDefault(u =>
            string.Equals(UnwrapOption(u.Kind), "architecture", StringComparison.OrdinalIgnoreCase))
            ?? result.Units.FirstOrDefault();

        var layers = new List<LayerDef>();
        var allowDocs = new Dictionary<(string From, string To), string>(TupleComparer.OrdinalIgnoreCase);
        var forbidDocs = new Dictionary<(string From, string To), string>(TupleComparer.OrdinalIgnoreCase);
        var strictAllow = false;
        var noCycles = new List<string>();
        string? ns = null;
        var name = fallbackName;
        var diagnostics = result.Diagnostics.ToList();

        var env = unit is null ? null : UnwrapOption(unit.Envelope);
        if (env is not null)
        {
            name = env.Id;
            ns = UnwrapOption(env.Namespace);

            var tree = UnwrapOption(unit!.Tree);
            var docsByNodeId = tree is not null
                ? SurfaceAst.collectLeadingDocs(tree.Root)
                : new Dictionary<Identity<SyntaxNode, NumericId>, string>();

            var layersDecl = CreateLayersDeclaration(layers);

            foreach (var blk in env.View.Blocks)
            {
                try
                {
                    var kw = blk.Opener.Keyword.Trim().ToLowerInvariant();
                    switch (kw)
                    {
                        case "layers":
                        case "layer":
                            Construct.projectAst(
                                layersDecl,
                                FSharpOption<string>.Some("layer"),
                                "id",
                                kw == "layer"
                                    ? [SurfaceAstNode.NewBlockDeclaration(blk)]
                                    : blk.Members);
                            break;

                        case "allow":
                        case "forbid":
                            var targetDocs = kw == "allow" ? allowDocs : forbidDocs;
                            docsByNodeId.TryGetValue(blk.Id, out var blockDoc);
                            CollectEdgeDocs(blk.Members, blockDoc, docsByNodeId, targetDocs);
                            break;

                        case "invariants":
                            var invView = UnitGrammar.view(blk.Members);
                            foreach (var prop in invView.Properties)
                            {
                                var key = prop.Key.Trim().ToLowerInvariant();
                                if (key == "strict_allow")
                                {
                                    var b = Construct.tryParseBool(FSharpOption<string>.Some(prop.ValueText));
                                    if (b is not null && FSharpOption<bool>.get_IsSome(b))
                                        strictAllow = b.Value;
                                }
                                else if (key == "no_cycles")
                                {
                                    noCycles.AddRange(ExtractValueItems(prop));
                                }
                            }
                            break;
                    }
                }
                catch (LanguageParseException ex)
                {
                    var diag = new LanguageDiagnostic(
                        new SourceSpan(0, 0, 0, 0),
                        ex.Message,
                        ex.Severity,
                        FSharpOption<string>.Some(ex.Code));
                    diagnostics.Add(new CompiledUnitDiagnostic(unit!.Path, diag));
                }
            }
        }

        var allowRules = new List<ArchEdgeRule>();
        var forbidRules = new List<ArchEdgeRule>();

        foreach (var edge in result.WiringGraph.Edges)
        {
            if (edge.Kind != WiringEdgeKind.Flow)
                continue;

            var scopeName = UnwrapOption(edge.Scope)?.Path.Text ?? "";
            var from = edge.From.Path.Text;
            var to = edge.To.Path.Text;

            if (string.Equals(scopeName, "allow", StringComparison.OrdinalIgnoreCase))
            {
                allowDocs.TryGetValue((from, to), out var doc);
                allowRules.Add(new ArchEdgeRule(from, to, ArchEdgeKind.Allow, doc));
            }
            else if (string.Equals(scopeName, "forbid", StringComparison.OrdinalIgnoreCase))
            {
                forbidDocs.TryGetValue((from, to), out var doc);
                forbidRules.Add(new ArchEdgeRule(from, to, ArchEdgeKind.Forbid, doc));
            }
        }

        return new ArchitectureSpec(
            name,
            ns,
            layers,
            allowRules,
            forbidRules,
            strictAllow,
            noCycles,
            diagnostics);
    }

    private static Construct.Declaration<LayerDef> CreateLayersDeclaration(List<LayerDef> sink)
    {
        var vocab = ListModule.OfSeq(["id", "kind", "pattern"]);
        var cellsToRow = FuncConvert.FromFunc<FSharpMap<string, string>, LayerDef>(map =>
        {
            var id = Construct.requireCell(map, "layers", "<layer>", "id");
            var kindOpt = Construct.tryCell(map, "kind");
            var kindRaw = UnwrapOption(kindOpt) ?? "assembly";
            var patternRaw = Construct.requireCell(map, "layers", id, "pattern");
            var patterns = PipeTable.splitCsv(patternRaw);

            var kind = kindRaw.Trim().ToLowerInvariant() switch
            {
                "namespace" => LayerKind.Namespace,
                "external" => LayerKind.External,
                "api" => LayerKind.Api,
                _ => LayerKind.Assembly,
            };

            return new LayerDef(id, kind, patterns);
        });

        var constructRow = FuncConvert.FromAction<LayerDef>(sink.Add);
        return new Construct.Declaration<LayerDef>("layers", vocab, cellsToRow, constructRow);
    }

    private static void CollectEdgeDocs(
        SurfaceAstNode[] members,
        string? blockDoc,
        IReadOnlyDictionary<Identity<SyntaxNode, NumericId>, string> docsByNodeId,
        Dictionary<(string From, string To), string> target)
    {
        foreach (var m in members)
        {
            if (m is SurfaceAstNode.FlowLinkDeclaration linkNode)
            {
                var link = linkNode.Item;
                var doc = docsByNodeId.TryGetValue(link.Id, out var lineDoc) ? lineDoc : blockDoc;
                if (!string.IsNullOrWhiteSpace(doc))
                    target[(link.FromNode, link.ToNode)] = doc;
            }
        }
    }

    private static IEnumerable<string> ExtractValueItems(PropertySyntax prop)
    {
        if (prop.Value is PropertyValueSyntax.BracketList bl)
            return bl.items.Select(i => PipeTable.unquote(i.Text)).Where(s => !string.IsNullOrWhiteSpace(s));
        if (prop.Value is PropertyValueSyntax.CommaList cl)
            return cl.items.Select(i => PipeTable.unquote(i.Text)).Where(s => !string.IsNullOrWhiteSpace(s));
        if (prop.Value is PropertyValueSyntax.StringLiteral sl)
        {
            var s = PipeTable.unquote(sl.Text);
            return string.IsNullOrWhiteSpace(s) ? [] : [s];
        }

        return PipeTable.splitBracketOrCommaItems(prop.ValueText);
    }

    private sealed class TupleComparer : IEqualityComparer<(string From, string To)>
    {
        public static readonly TupleComparer OrdinalIgnoreCase = new();

        public bool Equals((string From, string To) x, (string From, string To) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.From, y.From) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.To, y.To);

        public int GetHashCode((string From, string To) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.From),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.To));
    }
}
