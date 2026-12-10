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

    [Fact]
    public void Roslyn_engine_verifies_platform_arch_against_real_csharp_projects()
    {
        var specPath = Path.Combine(RepoRoot, "tools", "ArchitectureOracle", "specs", "platform.arch");
        var spec = ArchitectureSpecLoader.LoadFile(specPath);
        Assert.False(spec.HasErrors);

        var config = DetectCurrentBuildConfiguration();
        var report = new RoslynEngine().Verify(
            spec,
            new ArchitectureEngineOptions([], config, RepoRoot: RepoRoot));

        Assert.True(report.Passed, string.Join(Environment.NewLine, report.Results.Where(r => !r.Passed).SelectMany(r => r.Violations)));
        Assert.True(report.LoadedAssemblyCount > 50);
        Assert.True(report.LoadedTypeCount > 200);
    }

    [Fact]
    public void Roslyn_engine_reports_exact_file_and_line_for_api_and_layer_violations()
    {
        const string specText = """
            module architecture roslyn_probe
            namespace Test.Arch

            layers
                | id        | kind     | pattern              |
                | modeling  | assembly | Probe.Modeling.*     |
                | execution | assembly | Probe.Execution.*    |
                | fs_io     | api      | System.IO.File       |
            end layers

            forbid
                modeling -> execution
                modeling -> fs_io
            end forbid

            end architecture
            """;

        var spec = LoadInlineSpec(specText);
        Assert.False(spec.HasErrors);

        var execProject = new RoslynSourceProject(
            AssemblyName: "Probe.Execution.Worker",
            RootNamespace: "Probe.Execution",
            ProjectPath: "Probe.Execution.Worker.csproj",
            ProjectReferences: [],
            PackageReferences: [],
            Sources:
            [
                new RoslynSourceFile(
                    "Worker.cs",
                    """
                    namespace Probe.Execution;
                    public sealed class Worker { public int Run() => 42; }
                    """)
            ],
            MetadataReferencePaths: []);

        var modelingCleanUsing = new RoslynSourceProject(
            AssemblyName: "Probe.Modeling.Pure",
            RootNamespace: "Probe.Modeling",
            ProjectPath: "Probe.Modeling.Pure.csproj",
            ProjectReferences: ["Probe.Execution.Worker"],
            PackageReferences: [],
            Sources:
            [
                new RoslynSourceFile(
                    "ModelProbe.cs",
                    """
                    using System.IO;
                    using Probe.Execution;
                    namespace Probe.Modeling;
                    public sealed class ModelProbe
                    {
                        public bool Check() => File.Exists("a");
                        public int Bad() => new Worker().Run();
                    }
                    """)
            ],
            MetadataReferencePaths: []);

        var report = new RoslynEngine().Verify(
            spec,
            new ArchitectureEngineOptions([], InlineProjects: [execProject, modelingCleanUsing]));

        Assert.False(report.Passed);

        var fsRule = Assert.Single(report.Results, r => r.RuleId == "forbid modeling -> fs_io");
        Assert.False(fsRule.Passed);
        Assert.Contains(fsRule.Violations, v => v.Contains("ModelProbe.cs(6,", StringComparison.Ordinal) && v.Contains("System.IO.File", StringComparison.Ordinal));
        // `using System.IO;` on line 1 alone must not trigger the Api rule.
        Assert.DoesNotContain(fsRule.Violations, v => v.StartsWith("ModelProbe.cs(1,", StringComparison.Ordinal));

        var layerRule = Assert.Single(report.Results, r => r.RuleId == "forbid modeling -> execution");
        Assert.False(layerRule.Passed);
        Assert.Contains(layerRule.Violations, v => v.Contains("ModelProbe.cs(7,", StringComparison.Ordinal));
    }

    [Fact]
    public void Roslyn_engine_detects_cross_project_cycles_and_strict_allow()
    {
        const string specText = """
            module architecture roslyn_cycles
            namespace Test.Arch

            layers
                | id    | kind     | pattern |
                | alpha | assembly | Alpha.* |
                | beta  | assembly | Beta.*  |
            end layers

            invariants
                strict_allow = true
                no_cycles = [alpha, beta]
            end invariants

            end architecture
            """;

        var spec = LoadInlineSpec(specText);
        Assert.False(spec.HasErrors);

        var projA = new RoslynSourceProject(
            "Alpha.Core",
            "Alpha.Core",
            "Alpha.Core.csproj",
            ["Beta.Core"],
            [],
            [new RoslynSourceFile("A.cs", "namespace Alpha.Core; public sealed class A {}")],
            []);

        var projB = new RoslynSourceProject(
            "Beta.Core",
            "Beta.Core",
            "Beta.Core.csproj",
            ["Alpha.Core"],
            [],
            [new RoslynSourceFile("B.cs", "namespace Beta.Core; public sealed class B {}")],
            []);

        var report = new RoslynEngine().Verify(
            spec,
            new ArchitectureEngineOptions([], InlineProjects: [projA, projB]));

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId == "no_cycles" && r.Violations.Any(v => v.Contains("Alpha.Core", StringComparison.Ordinal)));
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId.StartsWith("strict_allow", StringComparison.Ordinal));
    }

    [Fact]
    public void Roslyn_engine_catches_real_fs_io_calls_in_execution_with_source_locations()
    {
        const string specText = """
            module architecture exec_fs_probe
            namespace Test.Arch

            layers
                | id        | kind     | pattern                        |
                | execution | assembly | AIGuiders.Platform.Execution.* |
                | fs_io     | api      | System.IO.File, System.IO.Directory |
            end layers

            forbid
                execution -> fs_io
            end forbid

            end architecture
            """;

        var spec = LoadInlineSpec(specText);
        Assert.False(spec.HasErrors);

        var config = DetectCurrentBuildConfiguration();
        var report = new RoslynEngine().Verify(
            spec,
            new ArchitectureEngineOptions([], config, RepoRoot: RepoRoot));

        Assert.False(report.Passed);
        var fsRule = Assert.Single(report.Results, r => r.RuleId == "forbid execution -> fs_io");
        Assert.False(fsRule.Passed);
        Assert.Contains(fsRule.Violations, v => v.Contains(".cs(", StringComparison.Ordinal));
    }
}
