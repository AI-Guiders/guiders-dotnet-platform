#nullable enable

using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Execution.LanguageIntelligence.Relations;

/// <summary>Unified anchor resolution across languages using Modeling <see cref="TextSpan"/> and <see cref="LineRange"/>.</summary>
public sealed record AnchorTextResolution(
    string Wire,
    string Detail,
    TextSpan Span,
    LineRange Range);

/// <summary>Language-specific resolver plugged into <see cref="BracketAnchorRouter"/>.</summary>
public interface IBracketAnchorLanguageResolver
{
    bool CanHandle(string? languageId);

    bool TryResolve(
        string filePath,
        string? sourceText,
        CodeEditResolveAxes axes,
        out TextSpan span,
        out string detail);
}

/// <summary>Routes parsed bracket anchor axes across language resolvers, text-needle fallback, and line corridors.</summary>
public sealed class BracketAnchorRouter(IEnumerable<IBracketAnchorLanguageResolver> resolvers)
{
    private readonly IReadOnlyList<IBracketAnchorLanguageResolver> _resolvers =
        resolvers?.ToList() ?? throw new ArgumentNullException(nameof(resolvers));

    public bool TryResolve(
        string filePath,
        string? languageId,
        string sourceText,
        string wire,
        out AnchorTextResolution resolution,
        out string detail)
    {
        resolution = default!;
        if (!BracketResolveBoundary.TryParseToAxes(wire, out var axes, out _))
        {
            detail = "invalid_anchor";
            return false;
        }

        return TryResolve(filePath, languageId, sourceText, wire, axes, out resolution, out detail);
    }

    public bool TryResolve(
        string filePath,
        string? languageId,
        string sourceText,
        string wire,
        CodeEditResolveAxes axes,
        out AnchorTextResolution resolution,
        out string detail)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        resolution = default!;

        foreach (var resolver in _resolvers)
        {
            if (resolver.CanHandle(languageId)
                && resolver.TryResolve(filePath, sourceText, axes, out var span, out detail))
            {
                var range = TextSpanModule.toLineRange(sourceText, span);
                resolution = new AnchorTextResolution(wire, detail, span, range);
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(axes.TextNeedle))
        {
            if (TextNeedle.TryFindUniqueLine(sourceText, axes.TextNeedle, out var needleSpan, out var needleRange, out detail))
            {
                resolution = new AnchorTextResolution(wire, detail, needleSpan, needleRange);
                return true;
            }

            return false;
        }

        if (axes.LineStart is int ls && ls >= 1)
        {
            var endOpt = axes.LineEnd is int le ? FSharpOption<int>.Some(le) : FSharpOption<int>.None;
            var span = TextSpanModule.forLineCorridor(sourceText, ls, endOpt);
            var range = TextSpanModule.toLineRange(sourceText, span);
            detail = "line";
            resolution = new AnchorTextResolution(wire, detail, span, range);
            return true;
        }

        detail = "unresolved_anchor";
        return false;
    }
}
