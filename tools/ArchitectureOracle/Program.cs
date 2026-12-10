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
            return args[0] switch
            {
                "check" => CheckSpec(args),
                "verify" => VerifySpec(args),
                "graph" => RenderGraph(args),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int CheckSpec(string[] args)
    {
        var specPath = RequireOption(args, "--spec");
        var langPath = OptionalOption(args, "--lang");
        var spec = ArchitectureSpecLoader.LoadFile(specPath, langPath);

        foreach (var d in spec.Diagnostics)
        {
            var code = d.Diagnostic.Code?.Value ?? "LP000";
            Console.Error.WriteLine($"{d.Path}({d.Diagnostic.Span.Line + 1},{d.Diagnostic.Span.Character + 1}): {d.Diagnostic.Severity} {code}: {d.Diagnostic.Message}");
        }

        if (spec.HasErrors)
            return 1;

        Console.WriteLine(
            $"OK {spec.Name} ({spec.Layers.Count} layers, {spec.AllowRules.Count} allow, {spec.ForbidRules.Count} forbid, strict={spec.StrictAllow})");
        return 0;
    }

    private static int VerifySpec(string[] args)
    {
        var specPath = RequireOption(args, "--spec");
        var langPath = OptionalOption(args, "--lang");
        var engineName = OptionalOption(args, "--engine") ?? "archunitnet";
        var rootDir = OptionalOption(args, "--root");
        var assembliesDir = OptionalOption(args, "--assemblies");
        var emitFmt = OptionalOption(args, "--emit");
        var outPath = OptionalOption(args, "--out");
        var config = OptionalOption(args, "--configuration");

        var spec = ArchitectureSpecLoader.LoadFile(specPath, langPath);
        if (spec.HasErrors)
        {
            foreach (var d in spec.Diagnostics)
                Console.Error.WriteLine($"{d.Path}: {d.Diagnostic.Message}");
            return 1;
        }

        IReadOnlyList<string> assemblyPaths =
            !string.IsNullOrWhiteSpace(assembliesDir)
                ? AssemblyDiscovery.DiscoverFromDirectory(assembliesDir)
                : !string.IsNullOrWhiteSpace(rootDir)
                    ? AssemblyDiscovery.DiscoverFromRepoRoot(rootDir, config)
                    : throw new ArgumentException("Either --root <repoRoot> or --assemblies <dir> is required.");

        IArchitectureEngine engine = engineName.Trim().ToLowerInvariant() switch
        {
            "archunitnet" => new ArchUnitNetEngine(),
            var other => throw new ArgumentException($"Unknown engine '{other}'. Supported: archunitnet."),
        };

        var report = engine.Verify(spec, new ArchitectureEngineOptions(assemblyPaths, config));
        Console.WriteLine($"Engine={report.EngineName} Assemblies={report.LoadedAssemblyCount} Types={report.LoadedTypeCount}");

        foreach (var res in report.Results)
        {
            Console.WriteLine($"  {res.Summary}");
            if (!res.Passed && !res.Skipped)
            {
                if (!string.IsNullOrWhiteSpace(res.DocComment))
                    Console.Error.WriteLine($"    note: {res.DocComment}");
                foreach (var v in res.Violations)
                    Console.Error.WriteLine($"    - {v}");
            }
        }

        if (!string.IsNullOrWhiteSpace(emitFmt))
        {
            var fmt = ParseDiagramFormat(emitFmt);
            var rendered = DiagramRenderEngine.Render(spec, fmt, report);
            WriteOrPrint(rendered, outPath);
        }

        return report.Passed ? 0 : 1;
    }

    private static int RenderGraph(string[] args)
    {
        var specPath = RequireOption(args, "--spec");
        var langPath = OptionalOption(args, "--lang");
        var fmtRaw = OptionalOption(args, "--fmt") ?? "mermaid";
        var outPath = OptionalOption(args, "--out");

        var spec = ArchitectureSpecLoader.LoadFile(specPath, langPath);
        if (spec.HasErrors)
        {
            foreach (var d in spec.Diagnostics)
                Console.Error.WriteLine($"{d.Path}: {d.Diagnostic.Message}");
            return 1;
        }

        var rendered = DiagramRenderEngine.Render(spec, ParseDiagramFormat(fmtRaw));
        WriteOrPrint(rendered, outPath);
        return 0;
    }

    private static DiagramFormat ParseDiagramFormat(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "dot" => DiagramFormat.Dot,
            "mermaid" => DiagramFormat.Mermaid,
            "plantuml" or "puml" => DiagramFormat.PlantUml,
            var other => throw new ArgumentException($"Unknown diagram format '{other}'. Use dot | mermaid | plantuml."),
        };

    private static void WriteOrPrint(string text, string? outPath)
    {
        if (string.IsNullOrWhiteSpace(outPath))
        {
            Console.WriteLine(text);
        }
        else
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, text);
            Console.WriteLine($"Wrote {outPath}");
        }
    }

    private static string RequireOption(string[] args, string flag) =>
        OptionalOption(args, flag) ?? throw new ArgumentException($"Missing required option {flag}.");

    private static string? OptionalOption(string[] args, string flag)
    {
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.Ordinal))
                return args[i + 1];
        }
        return null;
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"Unknown subcommand: {cmd}");
        PrintHelp();
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("architecture-oracle — Declarative .arch verification and diagram oracle (GUIDERS-ADR-0070)");
        Console.WriteLine("  check  --spec <file.arch> [--lang <architecture.lang>]");
        Console.WriteLine("  verify --spec <file.arch> (--root <repoRoot> | --assemblies <dir>) [--engine archunitnet] [--emit dot|mermaid|plantuml] [--out <file>]");
        Console.WriteLine("  graph  --spec <file.arch> --fmt dot|mermaid|plantuml [--out <file>]");
    }
}
