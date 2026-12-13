using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AIGuiders.Platform.Modeling.Graphs;

namespace AIGuiders.Platform.Execution.Graphs.Mermaid;

public sealed class MermaidCliRenderer : IMermaidGraphRenderer
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly MermaidProcessRunner _runner;
    private readonly Func<string?, string?> _locateExecutable;

    public MermaidCliRenderer()
        : this(DefaultRunProcessAsync, MmdcExecutableLocator.FindExecutable)
    {
    }

    public MermaidCliRenderer(
        MermaidProcessRunner runner,
        Func<string?, string?>? locateExecutable = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _locateExecutable = locateExecutable ?? MmdcExecutableLocator.FindExecutable;
    }

    public async Task<MermaidRenderResult> RenderMermaidAsync(
        string mermaidSource,
        MermaidOutputFormat format = MermaidOutputFormat.Svg,
        MermaidRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mermaidSource);
        options ??= new MermaidRenderOptions();

        var mmdcPath = _locateExecutable(options.MmdcPathOverride);
        if (string.IsNullOrWhiteSpace(mmdcPath))
        {
            return new MermaidRenderResult(
                false,
                format,
                "mmdc",
                [],
                null,
                "Mermaid CLI (mmdc) was not found. Install it via `npm install --prefix \"%TEMP%\\mmdc\" @mermaid-js/mermaid-cli` or set MERMAID_CLI_PATH.",
                null);
        }

        if (string.IsNullOrWhiteSpace(mermaidSource))
        {
            return new MermaidRenderResult(
                false,
                format,
                "mmdc",
                [],
                null,
                "Mermaid source is empty.",
                mmdcPath);
        }

        var workDir = Path.Combine(Path.GetTempPath(), "aiguiders-mmdc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            var ext = format switch
            {
                MermaidOutputFormat.Svg => "svg",
                MermaidOutputFormat.Png => "png",
                MermaidOutputFormat.Pdf => "pdf",
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
            };

            var inputPath = Path.Combine(workDir, "diagram.mmd");
            var outputPath = Path.Combine(workDir, $"diagram.{ext}");
            await File.WriteAllTextAsync(inputPath, mermaidSource, Utf8NoBom, cancellationToken);

            var effectiveOptions = options;
            if (string.IsNullOrWhiteSpace(options.PuppeteerConfigPath))
            {
                var browserPath = MmdcExecutableLocator.FindBrowserExecutable();
                if (!string.IsNullOrWhiteSpace(browserPath))
                {
                    var puppeteerConfigPath = Path.Combine(workDir, "puppeteer-config.json");
                    var puppeteerJson = JsonSerializer.Serialize(new
                    {
                        executablePath = browserPath,
                        args = new[] { "--no-sandbox", "--disable-gpu" },
                    });
                    await File.WriteAllTextAsync(puppeteerConfigPath, puppeteerJson, Utf8NoBom, cancellationToken);
                    effectiveOptions = options with { PuppeteerConfigPath = puppeteerConfigPath };
                }
            }

            var args = BuildArguments(inputPath, outputPath, format, effectiveOptions);
            var invocation = new MermaidProcessInvocation(
                mmdcPath,
                args,
                workDir,
                Math.Max(5, options.TimeoutSeconds));

            var output = await _runner(invocation, cancellationToken);
            if (output.ExitCode != 0 || !File.Exists(outputPath))
            {
                var detail = string.IsNullOrWhiteSpace(output.StdErr) ? output.StdOut : output.StdErr;
                return new MermaidRenderResult(
                    false,
                    format,
                    "mmdc",
                    [],
                    null,
                    $"mmdc exited with code {output.ExitCode}: {detail}".Trim(),
                    mmdcPath);
            }

            var bytes = await File.ReadAllBytesAsync(outputPath, cancellationToken);
            var text = format == MermaidOutputFormat.Svg ? Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF') : null;
            return new MermaidRenderResult(
                true,
                format,
                "mmdc",
                bytes,
                text,
                null,
                mmdcPath);
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir))
                {
                    Directory.Delete(workDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    public async Task<MermaidRenderResult> RenderGraphAsync<TId, TNode, TEdge>(
        Graph<TId, TNode, TEdge> graph,
        MermaidOptions<TId, TNode, TEdge> mermaidOptions,
        SvgOptions<TId, TNode, TEdge>? svgFallbackOptions = null,
        MermaidOutputFormat format = MermaidOutputFormat.Svg,
        MermaidRenderOptions? renderOptions = null,
        MermaidRenderEngine engine = MermaidRenderEngine.Auto,
        CancellationToken cancellationToken = default)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(mermaidOptions);

        if (engine == MermaidRenderEngine.BuiltinSvg)
        {
            if (format != MermaidOutputFormat.Svg)
            {
                return new MermaidRenderResult(
                    false,
                    format,
                    "builtin-svg",
                    [],
                    null,
                    "BuiltinSvg engine only supports MermaidOutputFormat.Svg.",
                    null);
            }

            if (svgFallbackOptions is null)
            {
                return new MermaidRenderResult(
                    false,
                    format,
                    "builtin-svg",
                    [],
                    null,
                    "svgFallbackOptions must be provided when using BuiltinSvg.",
                    null);
            }

            var svg = GraphProjection.toSvg(svgFallbackOptions, graph);
            return new MermaidRenderResult(
                true,
                MermaidOutputFormat.Svg,
                "builtin-svg",
                Encoding.UTF8.GetBytes(svg),
                svg,
                null,
                null);
        }

        var mermaidText = GraphProjection.toMermaid(mermaidOptions, graph);
        var mmdcResult = await RenderMermaidAsync(mermaidText, format, renderOptions, cancellationToken);
        if (mmdcResult.Success || engine == MermaidRenderEngine.MermaidCli)
        {
            return mmdcResult;
        }

        if (format == MermaidOutputFormat.Svg && svgFallbackOptions is not null)
        {
            var svg = GraphProjection.toSvg(svgFallbackOptions, graph);
            return new MermaidRenderResult(
                true,
                MermaidOutputFormat.Svg,
                "builtin-svg",
                Encoding.UTF8.GetBytes(svg),
                svg,
                null,
                mmdcResult.ExecutablePath);
        }

        return mmdcResult;
    }

    internal static IReadOnlyList<string> BuildArguments(
        string inputPath,
        string outputPath,
        MermaidOutputFormat format,
        MermaidRenderOptions options)
    {
        var args = new List<string>
        {
            "-i", inputPath,
            "-o", outputPath,
        };

        if (!string.IsNullOrWhiteSpace(options.Background))
        {
            args.Add("-b");
            args.Add(options.Background);
        }

        if (!string.IsNullOrWhiteSpace(options.Theme))
        {
            args.Add("-t");
            args.Add(options.Theme);
        }

        if (format == MermaidOutputFormat.Png && options.Scale > 0)
        {
            args.Add("-s");
            args.Add(options.Scale.ToString());
        }

        if (options.Width is > 0)
        {
            args.Add("-w");
            args.Add(options.Width.Value.ToString());
        }

        if (options.Height is > 0)
        {
            args.Add("-H");
            args.Add(options.Height.Value.ToString());
        }

        if (!string.IsNullOrWhiteSpace(options.PuppeteerConfigPath))
        {
            args.Add("-p");
            args.Add(options.PuppeteerConfigPath);
        }

        return args;
    }

    private static async Task<MermaidProcessOutput> DefaultRunProcessAsync(
        MermaidProcessInvocation invocation,
        CancellationToken cancellationToken)
    {
        var isCmdScript = OperatingSystem.IsWindows() &&
            (invocation.ExecutablePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
             invocation.ExecutablePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));

        var psi = new ProcessStartInfo
        {
            FileName = isCmdScript ? "cmd.exe" : invocation.ExecutablePath,
            WorkingDirectory = invocation.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (isCmdScript)
        {
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(invocation.ExecutablePath);
        }

        foreach (var arg in invocation.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start '{invocation.ExecutablePath}'.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(invocation.TimeoutSeconds));

        var stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill races.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new MermaidProcessOutput(-1, string.Empty, $"mmdc timed out after {invocation.TimeoutSeconds}s.");
        }

        var stdOut = await stdOutTask;
        var stdErr = await stdErrTask;
        return new MermaidProcessOutput(process.ExitCode, stdOut, stdErr);
    }
}
