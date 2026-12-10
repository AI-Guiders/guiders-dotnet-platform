using AIGuiders.Platform.Modeling.Language.Parse.Core;
using AIGuiders.Platform.Modeling.Language.Parse.Document;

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
