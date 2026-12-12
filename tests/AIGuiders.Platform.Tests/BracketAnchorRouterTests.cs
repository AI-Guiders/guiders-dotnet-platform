#nullable enable

using AIGuiders.Platform.Execution.Language.CSharp.Relations;
using AIGuiders.Platform.Execution.Language.Xml.Relations;
using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using Xunit;

namespace AIGuiders.Platform.Tests;

public sealed class BracketAnchorRouterTests
{
    private static BracketAnchorRouter CreateRouter() =>
        new([new CSharpBracketAnchorLanguageResolver(), new XmlBracketAnchorLanguageResolver()]);

    [Fact]
    public void Routes_csharp_member_and_computes_modeling_line_range()
    {
        const string source = """
            namespace Demo;

            public class Sample
            {
                public int Twice(int x) => x * 2;
            }
            """;

        var router = CreateRouter();
        Assert.True(
            router.TryResolve(
                "Sample.cs",
                "csharp",
                source,
                "[Kind:CodeEdit; File:Sample.cs; Member:Twice]",
                out var res,
                out var detail),
            detail);

        Assert.Equal(5, res.Span.StartLine);
        var slice = source.Substring(res.Range.Start, LineRangeModule.length(res.Range));
        Assert.Contains("Twice", slice, StringComparison.Ordinal);
    }

    [Fact]
    public void Routes_xml_element_and_text_needle_and_line_corridor()
    {
        const string xml = "<Project>\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n";
        var router = CreateRouter();

        Assert.True(
            router.TryResolve(
                "App.csproj",
                "msbuild",
                xml,
                "[Kind:CodeEdit; File:App.csproj; Element:Project/PropertyGroup/TargetFramework]",
                out var xmlRes,
                out var xmlDetail),
            xmlDetail);
        Assert.Equal(3, xmlRes.Span.StartLine);

        const string plain = "alpha\nunique target line\nomega\n";
        Assert.True(
            router.TryResolve(
                "Notes.txt",
                "plaintext",
                plain,
                "[Kind:CodeEdit; File:Notes.txt; Text:unique target line]",
                out var needleRes,
                out var needleDetail),
            needleDetail);
        Assert.Equal("line_needle", needleRes.Detail);
        Assert.Equal("unique target line", plain.Substring(needleRes.Range.Start, LineRangeModule.length(needleRes.Range)));

        Assert.True(
            router.TryResolve(
                "Notes.txt",
                "plaintext",
                plain,
                "[Kind:CodeEdit; File:Notes.txt; Line:1-2]",
                out var lineRes,
                out var lineDetail),
            lineDetail);
        Assert.Equal("line", lineRes.Detail);
        Assert.Equal("alpha\nunique target line", plain.Substring(lineRes.Range.Start, LineRangeModule.length(lineRes.Range)));
    }
}
