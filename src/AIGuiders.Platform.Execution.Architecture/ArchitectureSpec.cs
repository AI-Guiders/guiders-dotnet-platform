using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Language.Parse;
using AIGuiders.Platform.Modeling.Language.Parse.Core;
using AIGuiders.Platform.Modeling.Language.Parse.Document;
using AIGuiders.Platform.Modeling.Language.Parse.Lexing;
using AIGuiders.Platform.Modeling.Language.Parse.Project;
using AIGuiders.Platform.Modeling.Language.Parse.Syntax;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Execution.Architecture;

public readonly record struct LayerId : IEquatable<LayerId>
{
    public string Value { get; }

    public LayerId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public bool Equals(LayerId other) =>
        StringComparer.OrdinalIgnoreCase.Equals(Value, other.Value);

    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(Value ?? "");

    public override string ToString() => Value ?? "";
}

public enum LayerKind
{
    Assembly,
    Namespace,
    External,
    Api,
}

public sealed record LayerDef(LayerId Id, LayerKind Kind, string[] Patterns);

public enum ArchEdgeKind
{
    Allow,
    Deny,
}

public enum DefaultLayerPolicy
{
    Allow,
    Deny,
}

public sealed record ArchEdgeRule(LayerId From, LayerId To, ArchEdgeKind Kind, string? DocComment);

public sealed record ArchitectureSpec(
    string Name,
    string? Namespace,
    IReadOnlyList<LayerDef> Layers,
    IReadOnlyList<ArchEdgeRule> AllowRules,
    IReadOnlyList<ArchEdgeRule> DenyRules,
    DefaultLayerPolicy DefaultPolicy,
    IReadOnlyList<LayerId> NoCycles,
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

    public static ArchitectureSpec LoadFile(string specOrProjectPath, string? languagePath = null)
    {
        var fullPath = Path.GetFullPath(specOrProjectPath);
        var alphabet = LoadLanguage(languagePath);
        var defaultOpts = LanguageCompileOptionsModule.defaultFor(alphabet);
        var opts = new LanguageCompileOptions(false, defaultOpts.ProjectOptions, defaultOpts.Grammars);

        CompilationResult result;
        if (Directory.Exists(fullPath) || fullPath.EndsWith(".asproj", StringComparison.OrdinalIgnoreCase))
        {
            var projectDir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath)!;
            if (!Directory.Exists(projectDir))
                throw new DirectoryNotFoundException($"ASpec project directory not found: '{projectDir}'.");

            result = LanguageCompiler.compileProjectWithSource(
                DiskLanguageWorkspaceSource.Instance,
                alphabet,
                UnitProjectorRegistryModule.core,
                opts,
                projectDir);

            return FromCompilation(result, Path.GetFileNameWithoutExtension(fullPath));
        }

        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Architecture spec not found: '{fullPath}'.", fullPath);

        var text = File.ReadAllText(fullPath);
        result = LanguageCompiler.compileInMemory(
            alphabet,
            UnitProjectorRegistryModule.core,
            opts,
            [Tuple.Create(fullPath, text)]);

        return FromCompilation(result, Path.GetFileNameWithoutExtension(fullPath));
    }

    private static T? UnwrapOption<T>(FSharpOption<T>? opt) where T : class =>
        opt is not null && FSharpOption<T>.get_IsSome(opt) ? opt.Value : null;

    public static ArchitectureSpec FromCompilation(CompilationResult result, string fallbackName = "architecture")
    {
        var archUnits = result.Units
            .Where(u =>
            {
                var kind = UnwrapOption(u.Kind);
                return !string.Equals(kind, "project", StringComparison.OrdinalIgnoreCase);
            })
            .ToArray();

        var primaryUnit = archUnits.FirstOrDefault(u =>
            string.Equals(UnwrapOption(u.Kind), "system", StringComparison.OrdinalIgnoreCase))
            ?? archUnits.LastOrDefault();

        var layers = new List<LayerDef>();
        var allowDocs = new Dictionary<(LayerId From, LayerId To), string>();
        var denyDocs = new Dictionary<(LayerId From, LayerId To), string>();
        var defaultPolicy = DefaultLayerPolicy.Allow;
        var noCycles = new List<LayerId>();
        string? ns = null;
        var name = fallbackName;
        var diagnostics = result.Diagnostics.ToList();
        var layersDecl = CreateLayersDeclaration(layers);

        foreach (var unit in archUnits)
        {
            var env = UnwrapOption(unit.Envelope);
            if (env is null)
                continue;

            if (ReferenceEquals(unit, primaryUnit))
            {
                name = env.Id;
                ns = UnwrapOption(env.Namespace);
            }

            var tree = UnwrapOption(unit.Tree);
            var docsByNodeId = tree is not null
                ? SurfaceAst.collectLeadingDocs(tree.Root)
                : new Dictionary<Identity<SyntaxNode, NumericId>, string>();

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
                        case "deny":
                            var targetDocs = kw == "allow" ? allowDocs : denyDocs;
                            docsByNodeId.TryGetValue(blk.Id, out var blockDoc);
                            CollectEdgeDocs(blk.Members, blockDoc, docsByNodeId, targetDocs);
                            break;

                        case "invariants":
                            var invView = UnitGrammar.view(blk.Members);
                            foreach (var prop in invView.Properties)
                            {
                                var key = prop.Key.Trim().ToLowerInvariant();
                                if (key == "default")
                                {
                                    var rawPolicy = PipeTable.unquote(prop.ValueText).Trim().ToLowerInvariant();
                                    if (rawPolicy == "deny")
                                        defaultPolicy = DefaultLayerPolicy.Deny;
                                    else if (rawPolicy == "allow")
                                        defaultPolicy = DefaultLayerPolicy.Allow;
                                    else
                                    {
                                        var diag = new LanguageDiagnostic(
                                            new SourceSpan(0, 0, 0, 0),
                                            $"Invalid invariants.default '{prop.ValueText}'. Expected 'allow' or 'deny'.",
                                            LanguageDiagnosticSeverity.Error,
                                            FSharpOption<string>.Some("ARCH006"));
                                        diagnostics.Add(new CompiledUnitDiagnostic(unit.Path, diag));
                                    }
                                }
                                else if (key == "no_cycles")
                                {
                                    noCycles.AddRange(ExtractValueItems(prop).Select(s => new LayerId(s)));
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
                    diagnostics.Add(new CompiledUnitDiagnostic(unit.Path, diag));
                }
            }
        }

        var allowRules = new List<ArchEdgeRule>();
        var denyRules = new List<ArchEdgeRule>();

        foreach (var edge in result.WiringGraph.Edges)
        {
            if (edge.Kind != WiringEdgeKind.Flow)
                continue;

            var scopeName = UnwrapOption(edge.Scope)?.Path.Text ?? "";
            var from = new LayerId(edge.From.Path.Text);
            var to = new LayerId(edge.To.Path.Text);

            if (string.Equals(scopeName, "allow", StringComparison.OrdinalIgnoreCase))
            {
                allowDocs.TryGetValue((from, to), out var doc);
                allowRules.Add(new ArchEdgeRule(from, to, ArchEdgeKind.Allow, doc));
            }
            else if (string.Equals(scopeName, "deny", StringComparison.OrdinalIgnoreCase))
            {
                denyDocs.TryGetValue((from, to), out var doc);
                denyRules.Add(new ArchEdgeRule(from, to, ArchEdgeKind.Deny, doc));
            }
        }

        var spec = new ArchitectureSpec(
            name,
            ns,
            layers,
            allowRules,
            denyRules,
            defaultPolicy,
            noCycles,
            diagnostics);

        var unitPath = primaryUnit?.Path ?? fallbackName;
        var lawDiags = ArchitectureInvariantLaws.Evaluate(spec, unitPath);
        if (lawDiags.Count == 0)
            return spec;

        return spec with { Diagnostics = [.. diagnostics, .. lawDiags] };
    }

    private static Construct.Declaration<LayerDef> CreateLayersDeclaration(List<LayerDef> sink)
    {
        var vocab = ListModule.OfSeq(["id", "kind", "pattern"]);
        var cellsToRow = FuncConvert.FromFunc<FSharpMap<string, string>, LayerDef>(map =>
        {
            var idRaw = Construct.requireCell(map, "layers", "<layer>", "id");
            var kindOpt = Construct.tryCell(map, "kind");
            var kindRaw = UnwrapOption(kindOpt) ?? "assembly";
            var patternRaw = Construct.requireCell(map, "layers", idRaw, "pattern");
            var patterns = PipeTable.splitCsv(patternRaw);

            var kind = kindRaw.Trim().ToLowerInvariant() switch
            {
                "namespace" => LayerKind.Namespace,
                "external" => LayerKind.External,
                "api" => LayerKind.Api,
                _ => LayerKind.Assembly,
            };

            return new LayerDef(new LayerId(idRaw), kind, patterns);
        });

        var constructRow = FuncConvert.FromAction<LayerDef>(sink.Add);
        return new Construct.Declaration<LayerDef>("layers", vocab, cellsToRow, constructRow);
    }

    private static void CollectEdgeDocs(
        SurfaceAstNode[] members,
        string? blockDoc,
        IReadOnlyDictionary<Identity<SyntaxNode, NumericId>, string> docsByNodeId,
        Dictionary<(LayerId From, LayerId To), string> target)
    {
        foreach (var m in members)
        {
            if (m is SurfaceAstNode.FlowLinkDeclaration linkNode)
            {
                var link = linkNode.Item;
                var doc = docsByNodeId.TryGetValue(link.Id, out var lineDoc) ? lineDoc : blockDoc;
                if (!string.IsNullOrWhiteSpace(doc))
                    target[(new LayerId(link.FromNode), new LayerId(link.ToNode))] = doc;
            }
        }
    }

    private sealed class DiskLanguageWorkspaceSource : ILanguageWorkspaceSource
    {
        public static readonly DiskLanguageWorkspaceSource Instance = new();

        public bool FileExists(string path) => File.Exists(path);
        public bool DirectoryExists(string path) => Directory.Exists(path);

        public FSharpOption<string> TryReadText(string path) =>
            File.Exists(path) ? FSharpOption<string>.Some(File.ReadAllText(path)) : FSharpOption<string>.None;

        public string[] EnumerateFiles(string directory, string pattern, bool recursive) =>
            Directory.Exists(directory)
                ? Directory.GetFiles(directory, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                : [];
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
}

public static class ArchitectureInvariantLaws
{
    public static IReadOnlyList<CompiledUnitDiagnostic> Evaluate(ArchitectureSpec spec, string unitPath)
    {
        var diags = new List<CompiledUnitDiagnostic>();

        void AddError(string code, string message)
        {
            var d = new LanguageDiagnostic(
                new SourceSpan(0, 0, 0, 0),
                message,
                LanguageDiagnosticSeverity.Error,
                FSharpOption<string>.Some(code));
            diags.Add(new CompiledUnitDiagnostic(unitPath, d));
        }

        var layerIds = new HashSet<LayerId>();
        foreach (var layer in spec.Layers)
        {
            if (!layerIds.Add(layer.Id))
                AddError("ARCH001", $"Duplicate layer id '{layer.Id}'.");

            if (layer.Patterns.Length == 0 || layer.Patterns.All(string.IsNullOrWhiteSpace))
                AddError("ARCH002", $"Layer '{layer.Id}' must declare at least one pattern.");
        }

        if (spec.Layers.Count == 0)
            return diags;

        var allowSet = new HashSet<(LayerId From, LayerId To)>();
        foreach (var allow in spec.AllowRules)
        {
            if (!layerIds.Contains(allow.From))
                AddError("ARCH003", $"Unknown source layer '{allow.From}' in allow rule '{allow.From} -> {allow.To}'.");
            if (!layerIds.Contains(allow.To))
                AddError("ARCH003", $"Unknown target layer '{allow.To}' in allow rule '{allow.From} -> {allow.To}'.");
            allowSet.Add((allow.From, allow.To));
        }

        foreach (var deny in spec.DenyRules)
        {
            if (!layerIds.Contains(deny.From))
                AddError("ARCH003", $"Unknown source layer '{deny.From}' in deny rule '{deny.From} -> {deny.To}'.");
            if (!layerIds.Contains(deny.To))
                AddError("ARCH003", $"Unknown target layer '{deny.To}' in deny rule '{deny.From} -> {deny.To}'.");

            if (allowSet.Contains((deny.From, deny.To)))
                AddError("ARCH004", $"Contradictory rule: '{deny.From} -> {deny.To}' is declared in both allow and deny.");
        }

        foreach (var cycleLayer in spec.NoCycles)
        {
            if (!layerIds.Contains(cycleLayer))
                AddError("ARCH005", $"Unknown layer '{cycleLayer}' in invariants.no_cycles.");
        }

        return diags;
    }
}

