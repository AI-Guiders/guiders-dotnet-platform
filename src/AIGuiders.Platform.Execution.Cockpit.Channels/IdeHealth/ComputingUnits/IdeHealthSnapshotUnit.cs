#nullable enable

using AIGuiders.Platform.Execution.Cockpit.DataBus;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;
using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Paths;
using Microsoft.FSharp.Core;
using Bus = AIGuiders.Platform.Modeling.Cockpit.DataBus;

namespace AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth.ComputingUnits;

/// <summary>CCU: fold DataBus events (typed domain events + wire compatibility) into <see cref="IdeHealthInputSnapshot"/>.</summary>
public sealed class IdeHealthSnapshotUnit : IDisposable
{
    readonly IdeHealthScopeDecisionUnit _scopeDecision = IdeHealthScopeDecisionUnit.Default;
    readonly IdeHealthBuildTestsUnit _buildTests = IdeHealthBuildTestsUnit.Default;
    readonly IdeHealthDebugSegmentUnit _debugSegment = IdeHealthDebugSegmentUnit.Default;
    readonly IdeHealthGitSegmentUnit _gitSegment = IdeHealthGitSegmentUnit.Default;
    readonly IdeHealthIdeHostUnit _ideHostUnit = IdeHealthIdeHostUnit.Default;
    readonly IDisposable? _buildStateSubscription;
    readonly IDisposable? _buildStatusSubscription;
    readonly IDisposable? _testsStateSubscription;
    readonly IDisposable? _testsStatusSubscription;
    readonly IDisposable? _debugStateSubscription;
    readonly IDisposable? _debugStatusSubscription;
    readonly IDisposable? _gitStateSubscription;
    readonly IDisposable? _gitStatusSubscription;
    readonly IDisposable? _ideHostStateSubscription;
    readonly IDisposable? _startupProjectSubscription;
    readonly IDisposable? _startupProjectDomainSubscription;
    readonly object _stateLock = new();
    Bus.BuildStateSnapshot _buildSnapshot = Bus.BuildStateSnapshot.Empty;
    Bus.BuildHealthStatus? _domainBuildStatus;
    Bus.TestRunStatus? _domainTestsStatus;
    Bus.GitWorkingTreeStatus? _domainGitStatus;
    Bus.DebugHealthStatus? _domainDebugStatus;
    volatile bool _hasTestsStateFromBus;
    string _latestTestsSummaryFromBus = "";
    int _latestImpactedTestsBadgeFromBus;
    Bus.DebugSessionSnapshot _latestDebugSnapshot = Bus.DebugSessionSnapshot.Empty;
    string _latestGitLine = "Git: —";
    string _latestGitCockpitShort = "GIT · —";
    Bus.IdeHostStateChanged _latestIdeHost = Bus.IdeHostStateChanged.Empty;
    ProjectId? _latestStartupProject;
    bool _disposed;

    public IdeHealthSnapshotUnit(IDataBus dataBus)
    {
        _buildStateSubscription = dataBus.Subscribe<Bus.BuildStateChanged>(evt =>
        {
            lock (_stateLock)
            {
                _domainBuildStatus = null;
                _buildSnapshot = BuildStateFold.apply(_buildSnapshot, evt);
            }
        });
        _buildStatusSubscription = dataBus.Subscribe<Bus.BuildStatusEvent>(evt =>
        {
            lock (_stateLock)
                _domainBuildStatus = evt.Status;
        });
        _testsStateSubscription = dataBus.Subscribe<Bus.TestsStateChanged>(evt =>
        {
            lock (_stateLock)
            {
                _domainTestsStatus = null;
                _latestTestsSummaryFromBus = evt.Summary ?? "";
                _latestImpactedTestsBadgeFromBus = evt.ImpactedBadge;
                _hasTestsStateFromBus = true;
            }
        });
        _testsStatusSubscription = dataBus.Subscribe<Bus.TestsStatusEvent>(evt =>
        {
            lock (_stateLock)
                _domainTestsStatus = evt.Status;
        });
        _debugStateSubscription = dataBus.Subscribe<Bus.DebugStateChanged>(evt =>
        {
            lock (_stateLock)
            {
                _domainDebugStatus = null;
                _latestDebugSnapshot = evt.Snapshot;
            }
        });
        _debugStatusSubscription = dataBus.Subscribe<Bus.DebugStatusEvent>(evt =>
        {
            lock (_stateLock)
            {
                _domainDebugStatus = evt.Status;
                _latestDebugSnapshot = evt.Snapshot;
            }
        });
        _gitStateSubscription = dataBus.Subscribe<Bus.GitStateChanged>(evt =>
        {
            lock (_stateLock)
            {
                _domainGitStatus = null;
                _latestGitLine = evt.Line;
                _latestGitCockpitShort = evt.CockpitShort;
            }
        });
        _gitStatusSubscription = dataBus.Subscribe<Bus.GitStatusEvent>(evt =>
        {
            lock (_stateLock)
                _domainGitStatus = evt.Status;
        });
        _ideHostStateSubscription = dataBus.Subscribe<Bus.IdeHostStateChanged>(evt => _latestIdeHost = evt);
        _startupProjectSubscription = dataBus.Subscribe<Bus.StartupProjectPathChanged>(evt =>
        {
            _latestStartupProject = string.IsNullOrWhiteSpace(evt.ProjectPath)
                ? null
                : ProjectIdModule.create(LogicalPath.Create(evt.ProjectPath));
        });
        _startupProjectDomainSubscription = dataBus.Subscribe<Bus.StartupProjectEvent>(evt =>
        {
            _latestStartupProject = evt.Project is not null && FSharpOption<ProjectId>.get_IsSome(evt.Project)
                ? evt.Project.Value
                : null;
        });
    }

    public IdeHealthInputSnapshot Build(in IdeHealthChannelContext context)
    {
        _ = context;
        ObjectDisposedException.ThrowIf(_disposed, this);

        Bus.BuildStateSnapshot buildState;
        Bus.BuildHealthStatus? domainBuild;
        Bus.TestRunStatus? domainTests;
        Bus.GitWorkingTreeStatus? domainGit;
        Bus.DebugHealthStatus? domainDebug;
        string testSummary;
        int impactedTestsBadge;
        bool hasTests;
        string gitLine;
        string gitShort;
        Bus.DebugSessionSnapshot debugSnap;
        lock (_stateLock)
        {
            buildState = _buildSnapshot;
            domainBuild = _domainBuildStatus;
            domainTests = _domainTestsStatus;
            domainGit = _domainGitStatus;
            domainDebug = _domainDebugStatus;
            testSummary = _hasTestsStateFromBus ? _latestTestsSummaryFromBus : "";
            impactedTestsBadge = _hasTestsStateFromBus ? _latestImpactedTestsBadgeFromBus : 0;
            hasTests = _hasTestsStateFromBus;
            gitLine = _latestGitLine;
            gitShort = _latestGitCockpitShort;
            debugSnap = _latestDebugSnapshot;
        }

        var isBuilding = domainBuild is not null ? domainBuild.IsBuildRunning : buildState.IsBuilding;
        var hasTestSignal = domainTests is not null
            ? !domainTests.IsTestsIdle
            : hasTests && !string.IsNullOrWhiteSpace(testSummary);
        var scopeDecision = _scopeDecision.Decide(_latestStartupProject, isBuilding, hasTestSignal);

        IdeHealthSegmentInput buildSeg;
        IdeHealthSegmentInput testsSeg;
        if (domainBuild is not null || domainTests is not null)
        {
            var effectiveBuild = domainBuild ?? Modeling.Cockpit.Channels.IdeHealth.classifyBuild(buildState);
            var effectiveTests = domainTests ?? Bus.TestRunStatus.NewTestsImpacted(impactedTestsBadge);
            if (scopeDecision.Scope == IdeHealthScope.Project && !string.IsNullOrWhiteSpace(scopeDecision.ProjectPath))
            {
                buildSeg = IdeHealthFormattingUnit.Default.ProjectBuildSegment(scopeDecision.ProjectPath, effectiveBuild);
                testsSeg = domainTests is not null
                    ? IdeHealthFormattingUnit.Default.ProjectTestsSegment(scopeDecision.ProjectPath, effectiveTests)
                    : IdeHealthFormattingUnit.Default.ProjectTestsSegment(scopeDecision.ProjectPath, testSummary, impactedTestsBadge);
            }
            else
            {
                buildSeg = IdeHealthFormattingUnit.Default.BuildSegment(effectiveBuild);
                testsSeg = domainTests is not null
                    ? IdeHealthFormattingUnit.Default.TestsSegment(effectiveTests)
                    : IdeHealthFormattingUnit.Default.TestsSegment(testSummary, impactedTestsBadge);
            }
        }
        else
        {
            var buildTests = _buildTests.Compose(scopeDecision, buildState, testSummary, impactedTestsBadge);
            buildSeg = buildTests.Build;
            testsSeg = buildTests.Tests;
        }

        var debug = domainDebug is not null
            ? (scopeDecision.Scope == IdeHealthScope.Project && !string.IsNullOrWhiteSpace(scopeDecision.ProjectPath)
                ? IdeHealthFormattingUnit.Default.ProjectDebugSegment(scopeDecision.ProjectPath, domainDebug)
                : IdeHealthFormattingUnit.Default.DebugSegment(domainDebug))
            : _debugSegment.Compose(scopeDecision, debugSnap);

        var git = domainGit is not null
            ? IdeHealthFormattingUnit.Default.GitSegment(domainGit)
            : _gitSegment.Compose(gitLine, gitShort);

        var ideHost = _ideHostUnit.Compose(_latestIdeHost);

        return IdeHealthStrataComposer.Compose(
            new IdeHealthWorkspaceInput(git),
            new IdeHealthSolutionInput(buildSeg, testsSeg, debug),
            ideHost);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _buildStateSubscription?.Dispose();
        _buildStatusSubscription?.Dispose();
        _testsStateSubscription?.Dispose();
        _testsStatusSubscription?.Dispose();
        _debugStateSubscription?.Dispose();
        _debugStatusSubscription?.Dispose();
        _gitStateSubscription?.Dispose();
        _gitStatusSubscription?.Dispose();
        _ideHostStateSubscription?.Dispose();
        _startupProjectSubscription?.Dispose();
        _startupProjectDomainSubscription?.Dispose();
    }
}
