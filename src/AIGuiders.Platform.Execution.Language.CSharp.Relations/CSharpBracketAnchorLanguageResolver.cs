#nullable enable

using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;

namespace AIGuiders.Platform.Execution.Language.CSharp.Relations;

/// <summary>C# language adapter for <see cref="BracketAnchorRouter"/> backed by <see cref="CSharpBracketAnchorResolve"/>.</summary>
public sealed class CSharpBracketAnchorLanguageResolver : IBracketAnchorLanguageResolver
{
    public bool CanHandle(string? languageId) =>
        string.Equals(languageId, "csharp", StringComparison.OrdinalIgnoreCase)
        || string.Equals(languageId, "cs", StringComparison.OrdinalIgnoreCase);

    public bool TryResolve(
        string filePath,
        string? sourceText,
        CodeEditResolveAxes axes,
        out TextSpan span,
        out string detail)
    {
        if (CSharpBracketAnchorResolve.TryResolve(filePath, sourceText, axes, out var csRange, out detail))
        {
            span = new TextSpan(csRange.LineStart, csRange.ColumnStart, csRange.LineEnd, csRange.ColumnEnd);
            return true;
        }

        span = default!;
        return false;
    }
}
