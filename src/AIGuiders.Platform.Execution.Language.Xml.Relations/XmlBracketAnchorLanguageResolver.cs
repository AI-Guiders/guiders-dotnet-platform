#nullable enable

using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;

namespace AIGuiders.Platform.Execution.Language.Xml.Relations;

/// <summary>XML/XAML/MSBuild language adapter for <see cref="BracketAnchorRouter"/> backed by <see cref="XmlBracketAnchorResolve"/>.</summary>
public sealed class XmlBracketAnchorLanguageResolver : IBracketAnchorLanguageResolver
{
    public bool CanHandle(string? languageId) =>
        string.Equals(languageId, "xml", StringComparison.OrdinalIgnoreCase)
        || string.Equals(languageId, "xaml", StringComparison.OrdinalIgnoreCase)
        || string.Equals(languageId, "msbuild", StringComparison.OrdinalIgnoreCase);

    public bool TryResolve(
        string filePath,
        string? sourceText,
        CodeEditResolveAxes axes,
        out TextSpan span,
        out string detail)
    {
        if (string.IsNullOrWhiteSpace(axes.XmlPath))
        {
            span = default!;
            detail = "need_X";
            return false;
        }

        if (XmlBracketAnchorResolve.TryResolve(filePath, sourceText, axes, out var xmlResult, out detail))
        {
            var r = xmlResult.Range;
            span = new TextSpan(r.LineStart, r.ColumnStart, r.LineEnd, r.ColumnEnd);
            return true;
        }

        span = default!;
        return false;
    }
}
