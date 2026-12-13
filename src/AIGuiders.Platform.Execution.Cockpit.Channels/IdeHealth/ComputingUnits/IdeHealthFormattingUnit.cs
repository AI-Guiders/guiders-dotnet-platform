#nullable enable

using AIGuiders.Platform.Execution.Cockpit.ComputingUnits;
using AIGuiders.Platform.Modeling.Cockpit.Channels;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;

namespace AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth.ComputingUnits;

public sealed class IdeHealthFormattingUnit : ICockpitComputeUnit
{
    public static IdeHealthFormattingUnit Default { get; } = new();

    public IdeHealthSegmentInput BuildSegment(BuildHealthStatus status) => status switch
    {
        { IsBuildRunning: true } => new IdeHealthSegmentInput(
            "Build: running…",
            "BUILD…",
            IsBuildRunning: true,
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Solution),
        BuildHealthStatus.BuildSucceeded s => new IdeHealthSegmentInput(
            s.exitCode is { } ok ? $"Build: idle · last OK (exit {ok.Value})" : "Build: idle · last OK",
            "READY",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Solution),
        BuildHealthStatus.BuildFailed f => new IdeHealthSegmentInput(
            f.exitCode is { } err ? $"Build: idle · last failed (exit {err.Value})" : "Build: idle · last failed",
            "READY",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Solution),
        _ => new IdeHealthSegmentInput("Build: idle", "READY", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
    };

    public IdeHealthSegmentInput BuildSegment(BuildStateSnapshot s) =>
        BuildSegment(Modeling.Cockpit.Channels.IdeHealth.classifyBuild(s));

    public IdeHealthSegmentInput TestsSegment(TestRunStatus status) => status switch
    {
        { IsTestsRunning: true } => new IdeHealthSegmentInput("Tests: running…", "TST…", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
        TestRunStatus.TestsPassed p => new IdeHealthSegmentInput($"Tests: {p.passed} passed / {p.total}", $"{p.passed}/{p.total} ok", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
        TestRunStatus.TestsFailed f => new IdeHealthSegmentInput($"Tests: {f.failed} failed / {f.total}", $"{f.failed} fail", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
        TestRunStatus.TestsImpacted i => new IdeHealthSegmentInput($"Tests: impacted {i.impactedCount}", $"imp {i.impactedCount}", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
        _ => new IdeHealthSegmentInput("Tests: impacted 0", "imp 0", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
    };

    public IdeHealthSegmentInput TestsSegment(string? lastTestSummary, int impactedTestsBadge)
    {
        var line = !string.IsNullOrWhiteSpace(lastTestSummary)
            ? $"Tests: {lastTestSummary}"
            : $"Tests: impacted {impactedTestsBadge}";
        var cockpit = !string.IsNullOrWhiteSpace(lastTestSummary)
            ? (lastTestSummary.Length > 36 ? string.Concat(lastTestSummary.AsSpan(0, 33), "…") : lastTestSummary)
            : $"imp {impactedTestsBadge}";
        return new IdeHealthSegmentInput(line, cockpit, Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution);
    }

    public IdeHealthSegmentInput DebugSegment(DebugHealthStatus status) => status switch
    {
        DebugHealthStatus.DebugPaused p => new IdeHealthSegmentInput(
            $"Debug: paused · frames {p.frameCount}, vars {p.variableCount}",
            $"DBG · pause · {p.frameCount}fr",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Solution),
        var s when s.IsDebugRunning => new IdeHealthSegmentInput(
            "Debug: running…",
            "DBG · run",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Solution),
        _ => new IdeHealthSegmentInput("Debug: idle", "DBG · —", Stratum: IdeHealthStratum.Solution, Scope: IdeHealthScope.Solution),
    };

    public IdeHealthSegmentInput DebugSegment(
        bool hasActiveSession,
        bool executionStopped,
        int stackFrameCount,
        int variableCount) =>
        DebugSegment(Modeling.Cockpit.Channels.IdeHealth.classifyDebug(hasActiveSession, executionStopped, stackFrameCount, variableCount));

    public IdeHealthSegmentInput GitSegment(GitWorkingTreeStatus status) => status switch
    {
        GitWorkingTreeStatus.Clean c => new IdeHealthSegmentInput(
            $"Git: {BranchNameModule.toText(c.branch)}",
            $"GIT · {BranchNameModule.toText(c.branch)}",
            Stratum: IdeHealthStratum.Workspace),
        GitWorkingTreeStatus.Dirty d => new IdeHealthSegmentInput(
            $"Git: {BranchNameModule.toText(d.branch)} ({d.changedCount})",
            $"GIT · {BranchNameModule.toText(d.branch)} · {d.changedCount}",
            Stratum: IdeHealthStratum.Workspace),
        _ => new IdeHealthSegmentInput("Git: —", "GIT · —", Stratum: IdeHealthStratum.Workspace),
    };

    public IdeHealthSegmentInput GitSegment(string gitLine, string gitCockpitShort) =>
        new(gitLine, gitCockpitShort, Stratum: IdeHealthStratum.Workspace);

    public IdeHealthSegmentInput ProjectBuildSegment(string projectPath, BuildHealthStatus status) => status switch
    {
        { IsBuildRunning: true } => new IdeHealthSegmentInput(
            $"Build[{projectPath}]: running…",
            "BUILD…",
            IsBuildRunning: true,
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath),
        BuildHealthStatus.BuildSucceeded s => new IdeHealthSegmentInput(
            s.exitCode is { } ok ? $"Build[{projectPath}]: idle · last OK (exit {ok.Value})" : $"Build[{projectPath}]: idle · last OK",
            "READY",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath),
        BuildHealthStatus.BuildFailed f => new IdeHealthSegmentInput(
            f.exitCode is { } err ? $"Build[{projectPath}]: idle · last failed (exit {err.Value})" : $"Build[{projectPath}]: idle · last failed",
            "READY",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath),
        _ => new IdeHealthSegmentInput(
            $"Build[{projectPath}]: idle",
            "READY",
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath),
    };

    public IdeHealthSegmentInput ProjectBuildSegment(string projectPath, BuildStateSnapshot s) =>
        ProjectBuildSegment(projectPath, Modeling.Cockpit.Channels.IdeHealth.classifyBuild(s));

    public IdeHealthSegmentInput ProjectTestsSegment(string projectPath, TestRunStatus status)
    {
        var formatted = TestsSegment(status);
        var tail = formatted.LineText.StartsWith("Tests: ", StringComparison.Ordinal)
            ? formatted.LineText["Tests: ".Length..]
            : formatted.LineText;
        return new IdeHealthSegmentInput(
            $"Tests[{projectPath}]: {tail}",
            formatted.CockpitShort,
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath);
    }

    public IdeHealthSegmentInput ProjectTestsSegment(string projectPath, string? summary, int impactedTestsBadge)
    {
        var normalizedSummary = string.IsNullOrWhiteSpace(summary)
            ? $"impacted {impactedTestsBadge}"
            : summary;
        return new IdeHealthSegmentInput(
            $"Tests[{projectPath}]: {normalizedSummary}",
            normalizedSummary.Length > 36 ? string.Concat(normalizedSummary.AsSpan(0, 33), "…") : normalizedSummary,
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath);
    }

    public IdeHealthSegmentInput ProjectDebugSegment(string projectPath, DebugHealthStatus status) => status switch
    {
        DebugHealthStatus.DebugPaused p => ProjectDebugSegment(projectPath, $"paused · frames {p.frameCount}, vars {p.variableCount}"),
        var s when s.IsDebugRunning => ProjectDebugSegment(projectPath, "running…"),
        _ => ProjectDebugSegment(projectPath, "idle"),
    };

    public IdeHealthSegmentInput ProjectDebugSegment(string projectPath, string summary) =>
        new(
            $"Debug[{projectPath}]: {summary}",
            summary.Length > 36 ? string.Concat(summary.AsSpan(0, 33), "…") : summary,
            Stratum: IdeHealthStratum.Solution,
            Scope: IdeHealthScope.Project,
            ProjectPath: projectPath);
}
