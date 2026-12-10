using AIGuiders.Platform.Modeling.Language.Parse;
using AIGuiders.Platform.Modeling.Language.Parse.Document;
using AIGuiders.Platform.Modeling.Language.Parse.Project;
using AIGuiders.Platform.Tools.ArchitectureOracle;
using Xunit;

namespace AIGuiders.Platform.Tests;

public sealed class ArchitectureOracleTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static ArchitectureSpec LoadInlineSpec(string archText)
    {
        var alphabet = ArchitectureSpecLoader.LoadLanguage();
        var defaultOpts = LanguageCompileOptionsModule.defaultFor(alphabet);
        var opts = new LanguageCompileOptions(false, defaultOpts.ProjectOptions, defaultOpts.Grammars);
        var res = LanguageCompiler.compileInMemory(
            alphabet,
            UnitProjectorRegistryModule.core,
            opts,
            [Tuple.Create("inline.arch", archText)]);
        return ArchitectureSpecLoader.FromCompilation(res, "inline");
    }

    [Fact]
    public void Platform_arch_spec_compiles_and_passes_against_real_platform_assemblies()
    {
        var specPath = Path.Combine(RepoRoot, "tools", "ArchitectureOracle", "specs", "platform.arch");
        var spec = ArchitectureSpecLoader.LoadFile(specPath);

        Assert.False(spec.HasErrors);
        Assert.Equal("platform_layers", spec.Name);
        Assert.True(spec.Layers.Count >= 6);
        Assert.NotEmpty(spec.AllowRules);
        Assert.NotEmpty(spec.ForbidRules);

        var config = DetectCurrentBuildConfiguration();
        var assemblies = AssemblyDiscovery.DiscoverFromRepoRoot(RepoRoot, config);
        Assert.NotEmpty(assemblies);

        var report = new ArchUnitNetEngine().Verify(spec, new ArchitectureEngineOptions(assemblies, config));
        Assert.True(report.Passed, string.Join(Environment.NewLine, report.Results.Where(r => !r.Passed).SelectMany(r => r.Violations)));
        Assert.True(report.LoadedAssemblyCount > 10);
        Assert.True(report.LoadedTypeCount > 100);
    }

    private static string? DetectCurrentBuildConfiguration()
    {
        var tfmDir = Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var cfgDir = tfmDir is null ? null : Path.GetFileName(Path.GetDirectoryName(tfmDir));
        return cfgDir is "Debug" or "Release" ? cfgDir : null;
    }

    [Fact]
    public void Forbid_rule_and_diagram_renderer_report_real_dependency_violation()
    {
        const string violatingSpec = """
            module architecture test_violation
            namespace Test.Arch

            layers
                | id        | kind     | pattern                        |
                | execution | assembly | AIGuiders.Platform.Execution.* |
                | modeling  | assembly | AIGuiders.Platform.Modeling.*  |
            end layers

            allow
                modeling -> execution
            end allow

            /// Execution depends on Modeling in reality, so forbidding it must fail
            forbid
                execution -> modeling
            end forbid

            end architecture
            """;

        var spec = LoadInlineSpec(violatingSpec);
        Assert.False(spec.HasErrors);

        var assemblies = AssemblyDiscovery.DiscoverFromDirectory(AppContext.BaseDirectory);
        var report = new ArchUnitNetEngine().Verify(spec, new ArchitectureEngineOptions(assemblies));

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.From == "execution" && r.To == "modeling" && r.Violations.Count > 0);

        var dot = DiagramRenderEngine.Render(spec, DiagramFormat.Dot, report);
        var mermaid = DiagramRenderEngine.Render(spec, DiagramFormat.Mermaid, report);
        var puml = DiagramRenderEngine.Render(spec, DiagramFormat.PlantUml, report);

        Assert.Contains("VIOLATION", dot);
        Assert.Contains("VIOLATION", mermaid);
        Assert.Contains("VIOLATION", puml);
    }

    [Fact]
    public void Strict_allow_catches_undeclared_dependency_between_layers()
    {
        const string strictSpec = """
            module architecture test_strict
            namespace Test.Arch

            layers
                | id        | kind     | pattern                        |
                | execution | assembly | AIGuiders.Platform.Execution.* |
                | modeling  | assembly | AIGuiders.Platform.Modeling.*  |
            end layers

            invariants
                strict_allow = true
            end invariants

            end architecture
            """;

        var spec = LoadInlineSpec(strictSpec);
        Assert.False(spec.HasErrors);
        Assert.True(spec.StrictAllow);

        var assemblies = AssemblyDiscovery.DiscoverFromDirectory(AppContext.BaseDirectory);
        var report = new ArchUnitNetEngine().Verify(spec, new ArchitectureEngineOptions(assemblies));

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId.StartsWith("strict_allow", StringComparison.Ordinal));
    }

    [Fact]
    public void Invalid_arch_spec_surfaces_compiler_diagnostics()
    {
        const string badSpec = """
            module architecture broken
            layers
                | id | kind | pattern |
            """;

        var spec = LoadInlineSpec(badSpec);
        Assert.True(spec.HasErrors);
    }
}
