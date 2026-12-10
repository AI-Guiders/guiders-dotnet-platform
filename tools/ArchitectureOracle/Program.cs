using AIGuiders.Platform.Execution.Architecture;
using AIGuiders.Platform.Execution.Architecture.Engines.ArchUnitNet;
using AIGuiders.Platform.Execution.Architecture.Engines.Roslyn;
using AIGuiders.Platform.Execution.Architecture.Render;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args is ["-h"] or ["--help"])
        {
            PrintHelp();
            return 0;
        }

        try
        {
            var registry = new ArchitectureEngineRegistry()
                .Register(new ArchUnitNetEngine())
                .Register(new RoslynEngine());

            var opts = CliOptions.Parse(args);
            return args[0] switch
            {
                "check" => RunCheck(opts),
                "verify" => RunVerify(opts, registry),
                "graph" => RunGraph(opts, registry),
                var cmd => Unknown(cmd),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int RunCheck(CliOptions opts)
    {
        var spec = CompileSpecOrFail(opts);
        if (spec is null)
            return 1;

        Console.WriteLine(
            $"OK {spec.Name} ({spec.Layers.Count} layers, {spec.AllowRules.Count} allow, {spec.ForbidRules.Count} forbid, strict={spec.StrictAllow})");
        return 0;
    }

    private static int RunVerify(CliOptions opts, ArchitectureEngineRegistry registry)
    {
        var spec = CompileSpecOrFail(opts);
        if (spec is null)
            return 1;

        var request = opts.ToKernelRequest(registry);
        var reports = ArchitectureKernel.Verify(spec, registry, request);

        foreach (var report in reports)
        {
            Console.WriteLine($"Engine={report.EngineName} Assemblies={report.LoadedAssemblyCount} Types={report.LoadedTypeCount}");
            foreach (var res in report.Results)
            {
                Console.WriteLine($"  {res.Summary}");
                if (!res.Passed && !res.Skipped)
                {
                    if (!string.IsNullOrWhiteSpace(res.DocComment))
                        Console.Error.WriteLine($"    note: {res.DocComment}");
                    foreach (var v in res.Violations)
                        Console.Error.WriteLine($"    - {v.Format()}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(opts.EmitFormat))
        {
            var scene = ArchitectureKernel.BuildDeclaredScene(spec, reports);
            WriteRenderResult(ArchitectureRenderPipeline.Render(scene, opts.EmitFormat), opts.OutPath);
        }

        return reports.All(r => r.Passed) ? 0 : 1;
    }

    private static int RunGraph(CliOptions opts, ArchitectureEngineRegistry registry)
    {
        var spec = CompileSpecOrFail(opts);
        if (spec is null)
            return 1;

        var scene = opts.Actual
            ? ArchitectureKernel.BuildActualScene(spec, registry, opts.ToKernelRequest(registry))
            : ArchitectureKernel.BuildDeclaredScene(spec);

        if (scene.IsAllClear)
        {
            Console.WriteLine("Dark Cockpit: all clear (0 violations, 0 undeclared edges).");
            return 0;
        }

        WriteRenderResult(ArchitectureRenderPipeline.Render(scene, opts.Format ?? "elk"), opts.OutPath);
        return 0;
    }

    private static ArchitectureSpec? CompileSpecOrFail(CliOptions opts)
    {
        var specPath = opts.Require("--spec");
        var spec = ArchitectureSpecLoader.LoadFile(specPath, opts.LangPath);

        foreach (var d in spec.Diagnostics)
        {
            var code = d.Diagnostic.Code?.Value ?? "LP000";
            Console.Error.WriteLine($"{d.Path}({d.Diagnostic.Span.Line + 1},{d.Diagnostic.Span.Character + 1}): {d.Diagnostic.Severity} {code}: {d.Diagnostic.Message}");
        }

        return spec.HasErrors ? null : spec;
    }

    private static void WriteRenderResult(RenderResult result, string? outPath)
    {
        if (string.IsNullOrWhiteSpace(outPath))
        {
            Console.WriteLine(result.Text);
        }
        else
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, result.Text);
            Console.WriteLine($"Wrote {outPath}");
        }
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"Unknown subcommand: {cmd}");
        PrintHelp();
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("architecture-oracle — CompilerPipeline -> Kernel -> RenderPipeline (GUIDERS-ADR-0070 / 0071)");
        Console.WriteLine("  check  --spec <file.arch> [--lang <architecture.lang>]");
        Console.WriteLine("  verify --spec <file.arch> (--root <repoRoot> | --solution <slnx|sln> | --assemblies <dir>) [--engine archunitnet|roslyn|all] [--focus <from->to>] [--all-anchors] [--emit elk|abeta] [--out <file>]");
        Console.WriteLine("  graph  --spec <file.arch> [--fmt elk|abeta] [--actual --root <repoRoot> [--engine archunitnet|roslyn] [--all]] [--out <file>]");
    }

    private sealed record CliOptions(
        Dictionary<string, string> Values,
        HashSet<string> Flags)
    {
        public string? LangPath => Get("--lang");
        public string? Format => Get("--fmt");
        public string? EmitFormat => Get("--emit");
        public string? OutPath => Get("--out");
        public bool Actual => Flags.Contains("--actual");

        public string Require(string flag) =>
            Get(flag) ?? throw new ArgumentException($"Missing required option {flag}.");

        public string? Get(string flag) =>
            Values.TryGetValue(flag, out var v) ? v : null;

        public ArchitectureKernelRequest ToKernelRequest(ArchitectureEngineRegistry registry)
        {
            var engineRaw = Get("--engine") ?? "archunitnet";
            var root = Get("--root");
            var solution = Get("--solution");
            var assembliesDir = Get("--assemblies");
            var config = Get("--configuration");

            var resolvedEngines = registry.Resolve([engineRaw]);
            IReadOnlyList<string> assemblyPaths = [];
            if (resolvedEngines.Any(e => e.RequiresCompiledAssemblies))
            {
                assemblyPaths =
                    !string.IsNullOrWhiteSpace(assembliesDir)
                        ? AssemblyDiscovery.DiscoverFromDirectory(assembliesDir)
                        : !string.IsNullOrWhiteSpace(root)
                            ? AssemblyDiscovery.DiscoverFromRepoRoot(root, config)
                            : throw new ArgumentException("Either --root <repoRoot> or --assemblies <dir> is required.");
            }
            else if (string.IsNullOrWhiteSpace(root) && string.IsNullOrWhiteSpace(solution))
            {
                throw new ArgumentException("--root <repoRoot> or --solution <slnx|sln> is required for roslyn engine.");
            }

            var focusRaw = Get("--focus");
            (LayerId From, LayerId To)? focus = null;
            if (!string.IsNullOrWhiteSpace(focusRaw))
            {
                var sep = focusRaw.IndexOf("->", StringComparison.Ordinal);
                if (sep <= 0 || sep >= focusRaw.Length - 2)
                    throw new ArgumentException($"Invalid --focus '{focusRaw}'. Expected '<from>-><to>'.");
                focus = (new LayerId(focusRaw[..sep]), new LayerId(focusRaw[(sep + 2)..]));
            }

            return new ArchitectureKernelRequest(
                Engines: [engineRaw],
                AssemblyPaths: assemblyPaths,
                RepoRoot: root,
                SolutionPath: solution,
                Configuration: config,
                FocusEdge: focus,
                AllAnchors: Flags.Contains("--all-anchors"),
                IncludeAllowed: Flags.Contains("--all"));
        }

        public static CliOptions Parse(string[] args)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var flags = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 1; i < args.Length; i++)
            {
                var tok = args[i];
                if (tok is "--actual" or "--all" or "--all-anchors")
                {
                    flags.Add(tok);
                }
                else if (tok.StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
                {
                    values[tok] = args[++i];
                }
            }

            return new CliOptions(values, flags);
        }
    }
}
