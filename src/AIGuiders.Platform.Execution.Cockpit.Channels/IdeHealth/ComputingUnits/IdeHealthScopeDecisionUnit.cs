#nullable enable

using AIGuiders.Platform.Execution.Cockpit.ComputingUnits;
using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Paths;
using Microsoft.FSharp.Core;

namespace AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth.ComputingUnits;

public sealed class IdeHealthScopeDecisionUnit : ICockpitComputeUnit
{
    public static IdeHealthScopeDecisionUnit Default { get; } = new();

    public IdeHealthScopeDecision Decide(ProjectId? startupProject, bool isBuilding, bool hasTestSignal)
    {
        var projectOpt = startupProject is not null
            ? FSharpOption<ProjectId>.Some(startupProject)
            : FSharpOption<ProjectId>.None;

        return Modeling.Cockpit.Channels.IdeHealth.decideScope(projectOpt, isBuilding, hasTestSignal) switch
        {
            Modeling.Cockpit.Channels.IdeHealthScopeDecision.ProjectScope p =>
                new IdeHealthScopeDecision(IdeHealthScope.Project, ProjectIdModule.path(p.project).Value),
            _ => new IdeHealthScopeDecision(IdeHealthScope.Solution, null),
        };
    }

    public IdeHealthScopeDecision Decide(string? startupProjectPath, bool isBuilding, string? lastTestSummary)
    {
        var pid = string.IsNullOrWhiteSpace(startupProjectPath)
            ? null
            : ProjectIdModule.create(LogicalPath.Create(startupProjectPath));
        return Decide(pid, isBuilding, !string.IsNullOrWhiteSpace(lastTestSummary));
    }
}
