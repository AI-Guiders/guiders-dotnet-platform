using AIGuiders.Platform.Execution.Architecture;
using AIGuiders.Platform.Execution.Architecture.Engines.ArchUnitNet;
using AIGuiders.Platform.Execution.Architecture.Engines.Roslyn;
using AIGuiders.Platform.Execution.Architecture.Render;
using AIGuiders.Platform.Execution.Language.CSharp.Relations;
using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.Language.Parse;
using AIGuiders.Platform.Modeling.Language.Parse.Document;
using AIGuiders.Platform.Modeling.Language.Parse.Project;
using AIGuiders.Platform.Tools.ArchitectureOracle.DataAcquisition;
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

    private static EngineReport VerifyWith(IArchitectureEngine engine, ArchitectureSpec spec, ArchitectureEngineOptions options) =>
        new ArchitecturePolicy(spec).Evaluate(engine.Observe(spec.Layers, options));

    private static EngineReport VerifyRoslynInline(
        ArchitectureSpec spec,
        IReadOnlyList<RoslynSourceProject> inlineProjects) =>
        new ArchitecturePolicy(spec).Evaluate(
            new RoslynEngine().Observe(spec.Layers, new ArchitectureEngineOptions([]), inlineProjects));

    [Fact]
    public void Platform_aspec_compiles_and_passes_against_real_platform_assemblies()
    {
        var specPath = Path.Combine(RepoRoot, "tools", "ArchitectureOracle", "specs", "platform.as");
        var spec = ArchitectureSpecLoader.LoadFile(specPath);

        Assert.False(spec.HasErrors);
        Assert.Equal("platform_layers", spec.Name);
        Assert.True(spec.Layers.Count >= 7);
        Assert.NotEmpty(spec.AllowRules);
        Assert.NotEmpty(spec.DenyRules);
        Assert.Equal(DefaultLayerPolicy.Allow, spec.DefaultPolicy);

        var config = DetectCurrentBuildConfiguration();
        var assemblies = AssemblyDiscovery.DiscoverFromRepoRoot(RepoRoot, config);
        Assert.NotEmpty(assemblies);

        var report = VerifyWith(new ArchUnitNetEngine(), spec, new ArchitectureEngineOptions(assemblies, config));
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
    public void Deny_rule_and_diagram_renderer_report_real_dependency_violation()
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

            /// Execution depends on Modeling in reality, so denying it must fail
            deny
                execution -> modeling
            end deny

            end architecture
            """;

        var spec = LoadInlineSpec(violatingSpec);
        Assert.False(spec.HasErrors);

        var assemblies = AssemblyDiscovery.DiscoverFromDirectory(AppContext.BaseDirectory);
        var report = VerifyWith(new ArchUnitNetEngine(), spec, new ArchitectureEngineOptions(assemblies));

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.From == new LayerId("execution") && r.To == new LayerId("modeling") && r.Violations.Count > 0);

        var scene = ArchitectureKernel.BuildDeclaredScene(spec, [report]);
        var elk = ArchitectureRenderPipeline.Render(scene, "elk").Text;
        var abeta = ArchitectureRenderPipeline.Render(scene, "abeta").Text;

        Assert.Contains("layout: elk", elk);
        Assert.Contains("DENIED", elk);
        Assert.Contains("architecture-beta", abeta);
        Assert.Contains("service execution", abeta);
    }

    [Fact]
    public void Default_deny_catches_undeclared_dependency_between_layers()
    {
        const string strictSpec = """
            module architecture test_default_deny
            namespace Test.Arch

            layers
                | id        | kind     | pattern                        |
                | execution | assembly | AIGuiders.Platform.Execution.* |
                | modeling  | assembly | AIGuiders.Platform.Modeling.*  |
            end layers

            invariants
                default = deny
            end invariants

            end architecture
            """;

        var spec = LoadInlineSpec(strictSpec);
        Assert.False(spec.HasErrors);
        Assert.Equal(DefaultLayerPolicy.Deny, spec.DefaultPolicy);

        var assemblies = AssemblyDiscovery.DiscoverFromDirectory(AppContext.BaseDirectory);
        var report = VerifyWith(new ArchUnitNetEngine(), spec, new ArchitectureEngineOptions(assemblies));

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId.StartsWith("default_deny", StringComparison.Ordinal));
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
    public void Roslyn_engine_verifies_platform_aspec_against_real_csharp_projects()
    {
        var specPath = Path.Combine(RepoRoot, "tools", "ArchitectureOracle", "specs", "platform.as");
        var spec = ArchitectureSpecLoader.LoadFile(specPath);
        Assert.False(spec.HasErrors);

        var config = DetectCurrentBuildConfiguration();
        var report = VerifyWith(
            new RoslynEngine(),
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

            deny
                modeling -> execution
                modeling -> fs_io
            end deny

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

        var report = VerifyRoslynInline(spec, [execProject, modelingCleanUsing]);

        Assert.False(report.Passed);

        var fsRule = Assert.Single(report.Results, r => r.RuleId == "deny modeling -> fs_io");
        Assert.False(fsRule.Passed);
        var fsWitness = Assert.Single(fsRule.Violations, v => v.TargetSymbol.Contains("System.IO.File", StringComparison.Ordinal) && v.CodeEditAnchor is not null);
        // `using System.IO;` alone must not trigger the Api rule.
        Assert.DoesNotContain(fsRule.Violations, v => v.FormatAnchor().Contains("using System.IO", StringComparison.Ordinal));

        // Direct typed RelationSpec.CodeEdit resolution without string round-tripping:
        var directResolved = CSharpBracketAnchorResolve.TryResolve(
            "ModelProbe.cs",
            modelingCleanUsing.Sources[0].Text,
            fsWitness.CodeEditAnchor!,
            out var directRange,
            out var directDetail);
        Assert.True(directResolved, $"Failed to resolve typed CodeEditAnchor: {directDetail}");
        Assert.Equal(6, directRange.LineStart);

        // Printed bracket anchor also round-trips cleanly via RelationSpecWireBoundary:
        var anchorText = fsWitness.FormatAnchor();
        var parsedSpec = RelationSpecWireBoundary.TryParseKindSpec(anchorText);
        Assert.NotNull(parsedSpec);
        var wireResolved = CSharpBracketAnchorResolve.TryResolve(
            "ModelProbe.cs",
            modelingCleanUsing.Sources[0].Text,
            parsedSpec!,
            out var wireRange,
            out var wireDetail);
        Assert.True(wireResolved, $"Failed to resolve wire '{anchorText}': {wireDetail}");
        Assert.Equal(6, wireRange.LineStart);

        var layerRule = Assert.Single(report.Results, r => r.RuleId == "deny modeling -> execution");
        Assert.False(layerRule.Passed);
        Assert.Contains(layerRule.Violations, v => v.FormatAnchor().Contains("Member:Bad", StringComparison.Ordinal));

        // Dark Cockpit render must hide Allowed edges when includeAllowed=false and emit ELK + A-beta cleanly.
        var observed = new RoslynEngine().Observe(
            spec.Layers,
            new ArchitectureEngineOptions([]),
            [execProject, modelingCleanUsing]);
        var darkScene = new ArchitecturePolicy(spec).BuildActualScene(observed, includeAllowed: false);
        var darkElk = ArchitectureRenderPipeline.Render(darkScene, "elk").Text;
        var darkAbeta = ArchitectureRenderPipeline.Render(darkScene, "abeta").Text;
        Assert.Contains("layout: elk", darkElk);
        Assert.Contains("DENIED", darkElk);
        Assert.Contains("1 proj", darkElk);
        Assert.Contains("architecture-beta", darkAbeta);
        Assert.Contains("service modeling", darkAbeta);
    }

    [Fact]
    public void Roslyn_engine_detects_cross_project_cycles_and_default_deny()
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
                default = deny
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

        var report = VerifyRoslynInline(spec, [projA, projB]);

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId == "no_cycles" && r.Violations.Any(v => v.TargetSymbol.Contains("Alpha.Core", StringComparison.Ordinal)));
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId.StartsWith("default_deny", StringComparison.Ordinal));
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

            deny
                execution -> fs_io
            end deny

            end architecture
            """;

        var spec = LoadInlineSpec(specText);
        Assert.False(spec.HasErrors);

        var config = DetectCurrentBuildConfiguration();
        var report = VerifyWith(
            new RoslynEngine(),
            spec,
            new ArchitectureEngineOptions([], config, RepoRoot: RepoRoot));

        Assert.False(report.Passed);
        var fsRule = Assert.Single(report.Results, r => r.RuleId == "deny execution -> fs_io");
        Assert.False(fsRule.Passed);
        Assert.Contains(fsRule.Violations, v => v.CodeEditAnchor is not null && v.FormatAnchor().Contains("[Kind:CodeEdit; File:", StringComparison.Ordinal));
    }

    [Fact]
    public void Spec_invariant_laws_catch_contradictions_and_unknown_layers()
    {
        const string badSpec = """
            module architecture contradictory
            namespace Test.Arch

            layers
                | id | kind     | pattern     |
                | a  | assembly | Test.A.*    |
                | b  | assembly | Test.B.*    |
            end layers

            allow
                a -> b
            end allow

            deny
                a -> b
                a -> ghost
            end deny

            invariants
                no_cycles = [a, missing_layer]
            end invariants

            end architecture
            """;

        var spec = LoadInlineSpec(badSpec);
        Assert.True(spec.HasErrors);
        Assert.Contains(spec.Diagnostics, d => d.Diagnostic.Code?.Value == "ARCH004");
        Assert.Contains(spec.Diagnostics, d => d.Diagnostic.Code?.Value == "ARCH003");
        Assert.Contains(spec.Diagnostics, d => d.Diagnostic.Code?.Value == "ARCH005");
    }

    [Fact]
    public void Architecture_beta_renderer_chains_junction_buses_without_port_collisions()
    {
        var nodes = new[]
        {
            new SceneNode(new LayerId("n1"), LayerKind.Assembly, SceneGroup.Platform),
            new SceneNode(new LayerId("n2"), LayerKind.Assembly, SceneGroup.Platform),
            new SceneNode(new LayerId("n3"), LayerKind.Assembly, SceneGroup.Platform),
            new SceneNode(new LayerId("n4"), LayerKind.Assembly, SceneGroup.Platform),
            new SceneNode(new LayerId("hub"), LayerKind.Api, SceneGroup.Boundaries),
        };

        var edges = new[]
        {
            new SceneEdge(new LayerId("n1"), new LayerId("hub"), ActualEdgeStatus.Denied, ["N1"]),
            new SceneEdge(new LayerId("n2"), new LayerId("hub"), ActualEdgeStatus.Denied, ["N2"]),
            new SceneEdge(new LayerId("n3"), new LayerId("hub"), ActualEdgeStatus.Denied, ["N3"]),
            new SceneEdge(new LayerId("n4"), new LayerId("hub"), ActualEdgeStatus.Denied, ["N4"]),
        };

        var scene = new ArchitectureScene("bus_test", IsActual: true, DarkCockpit: true, nodes, edges);
        var busGraph = MermaidArchitectureBetaRenderer.BuildBusGraph(scene);

        Assert.Equal(2, busGraph.Nodes.Count(n => n.Kind == BusNodeKind.Junction));
        // Graph invariant: no two edges may land on the same (ToId, ToPort) on any junction or service.
        var usedInputs = new HashSet<(string ToId, BusPort ToPort)>();
        foreach (var e in busGraph.Edges)
            Assert.True(usedInputs.Add((e.ToId, e.ToPort)), $"Port collision at {e.ToId}:{e.ToPort}");

        var abeta = ArchitectureRenderPipeline.Render(scene, "abeta").Text;
        Assert.Contains("junction bus_hub_0", abeta);
        Assert.Contains("junction bus_hub_1", abeta);
        Assert.Contains("bus_hub_0:R --> L:bus_hub_1", abeta);
        Assert.Contains("bus_hub_1:R --> L:hub", abeta);
    }

    [Fact]
    public void ArchitectureOracle_passes_its_own_self_spec_on_both_engines()
    {
        var selfSpecPath = Path.Combine(RepoRoot, "tools", "ArchitectureOracle", "specs", "architecture-oracle.as");
        var spec = ArchitectureSpecLoader.LoadFile(selfSpecPath);
        Assert.False(spec.HasErrors, string.Join(Environment.NewLine, spec.Diagnostics.Select(d => d.Diagnostic.Message)));

        var config = DetectCurrentBuildConfiguration();
        var assemblies = AssemblyDiscovery.DiscoverFromRepoRoot(RepoRoot, config);

        var archReport = VerifyWith(new ArchUnitNetEngine(), spec, new ArchitectureEngineOptions(assemblies, config));
        Assert.True(archReport.Passed, string.Join(Environment.NewLine, archReport.Results.Where(r => !r.Passed).SelectMany(r => r.Violations.Select(v => v.Format()))));

        var roslynReport = VerifyWith(new RoslynEngine(), spec, new ArchitectureEngineOptions([], config, RepoRoot: RepoRoot));
        Assert.True(roslynReport.Passed, string.Join(Environment.NewLine, roslynReport.Results.Where(r => !r.Passed).SelectMany(r => r.Violations.Select(v => v.Format()))));
    }

    [Fact]
    public void Aspec_reverse_generates_valid_multi_file_asproj_that_compiles_cleanly()
    {
        var projects = new[]
        {
            new ReverseProjectItem("Sample.Core.Identity", "src/Sample.Core.Identity/Sample.Core.Identity.csproj"),
            new ReverseProjectItem("Sample.Execution.Host", "src/Sample.Execution.Host/Sample.Execution.Host.csproj"),
            new ReverseProjectItem("Sample.Tests", "tests/Sample.Tests/Sample.Tests.csproj"),
        };
        var edges = new[]
        {
            new ReverseProjectEdge("Sample.Execution.Host", "Sample.Core.Identity"),
            new ReverseProjectEdge("Sample.Tests", "Sample.Execution.Host"),
        };

        var plan = AspecReversePlanner.BuildFromSolution("sample_app", "Sample.Arch", projects, edges);
        Assert.Contains(plan.Files, f => f.RelativePath == "sample_app.asproj");
        Assert.Contains(plan.Files, f => f.RelativePath == "topology.as");
        Assert.Contains(plan.Files, f => f.RelativePath == "boundaries.as");
        Assert.Contains(plan.Files, f => f.RelativePath.StartsWith("layers/", StringComparison.Ordinal));

        var tmpDir = Path.Combine(Path.GetTempPath(), "aspec-reverse-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var f in plan.Files)
            {
                var full = Path.Combine(tmpDir, f.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, f.Content);
            }

            var asproj = Path.Combine(tmpDir, "sample_app.asproj");
            var spec = ArchitectureSpecLoader.LoadFile(asproj);
            Assert.False(spec.HasErrors, string.Join(Environment.NewLine, spec.Diagnostics.Select(d => d.Diagnostic.Message)));
            Assert.Contains(spec.Layers, l => l.Id == new LayerId("core_identity"));
            Assert.Contains(spec.Layers, l => l.Id == new LayerId("execution_host"));
            Assert.Contains(spec.AllowRules, r => r.From == new LayerId("execution_host") && r.To == new LayerId("core_identity"));
            Assert.DoesNotContain(spec.Layers, l => l.Id.Value.Contains("tests", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void Aspec_scaffold_generates_slnx_and_projects_that_verify_cleanly_under_roslyn()
    {
        const string specText = """
            module architecture greenfield_app
            namespace Greenfield.App

            layers
                with
                    kind = assembly
                end with

                | id        | pattern                  |
                | core      | Greenfield.App.Core      |
                | execution | Greenfield.App.Execution |
            end layers

            allow
                execution -> core
            end allow

            deny
                core -> execution
            end deny

            invariants
                default = deny
                no_cycles = [core, execution]
            end invariants

            end architecture
            """;

        var spec = LoadInlineSpec(specText);
        Assert.False(spec.HasErrors);

        var plan = AspecScaffoldPlanner.BuildFromSpec(spec, new ScaffoldOptions("GreenfieldApp", "net11.0"));
        var tmpDir = Path.Combine(Path.GetTempPath(), "aspec-scaffold-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var summary = DotNetScaffoldDal.Execute(plan, tmpDir);
            Assert.True(File.Exists(summary.SolutionPath));
            Assert.Equal(2, summary.ProjectsCreated);
            Assert.Equal(1, summary.ReferencesAdded);

            var report = VerifyWith(
                new RoslynEngine(),
                spec,
                new ArchitectureEngineOptions([], RepoRoot: tmpDir, SolutionPath: summary.SolutionPath));

            Assert.True(report.Passed, string.Join(Environment.NewLine, report.Results.Where(r => !r.Passed).SelectMany(r => r.Violations.Select(v => v.Format()))));
            Assert.Equal(2, report.LoadedAssemblyCount);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void ArchitecturePolicy_evaluates_observed_graph_and_cycles_without_any_engine()
    {
        const string specText = """
            module architecture pure_domain
            namespace Pure.Domain

            layers
                | id   | kind     | pattern   |
                | core | assembly | Pure.Core |
                | app  | assembly | Pure.App  |
            end layers

            allow
                app -> core
            end allow

            invariants
                default = deny
                no_cycles = [core, app]
            end invariants

            end architecture
            """;

        var spec = LoadInlineSpec(specText);
        Assert.False(spec.HasErrors);

        var coreId = new LayerId("core");
        var appId = new LayerId("app");

        var observed = new ObservedArchitecture(
            EngineName: "synthetic",
            LoadedAssemblyCount: 2,
            LoadedTypeCount: 10,
            LayerStats: new Dictionary<LayerId, ObservedLayerStats>
            {
                [coreId] = new(1, 5),
                [appId] = new(1, 5),
            },
            Edges:
            [
                new ObservedLayerEdge(appId, coreId, ["Pure.App"], []),
                new ObservedLayerEdge(coreId, appId, ["Pure.Core"], [new ViolationWitness("Pure.Core", "Pure.App.Service")]),
            ],
            ProjectGraph: new ObservedDependencyGraph(
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Pure.App"] = ["Pure.Core"],
                    ["Pure.Core"] = ["Pure.App"],
                },
                new Dictionary<string, IReadOnlySet<LayerId>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Pure.App"] = new HashSet<LayerId> { appId },
                    ["Pure.Core"] = new HashSet<LayerId> { coreId },
                }),
            Warnings: []);

        var policy = new ArchitecturePolicy(spec);
        var report = policy.Evaluate(observed);

        Assert.False(report.Passed);
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId == "default_deny core -> app");
        Assert.Contains(report.Results, r => !r.Passed && r.RuleId == "no_cycles");

        var darkScene = policy.BuildActualScene(observed, includeAllowed: false);
        var edge = Assert.Single(darkScene.Edges);
        Assert.Equal(coreId, edge.From);
        Assert.Equal(appId, edge.To);
        Assert.Equal(ActualEdgeStatus.Denied, edge.Status);
    }
}
