#nullable enable

using AIGuiders.Platform.Execution.Cockpit.ComputingUnits;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;

namespace AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth.ComputingUnits;

public sealed class IdeHealthDebugSummaryUnit : ICockpitComputeUnit
{
    public static IdeHealthDebugSummaryUnit Default { get; } = new();

    public DebugHealthStatus Classify(in DebugSessionSnapshot snapshot)
    {
        var variableCount = snapshot.VariableRootScopes.Sum(scope => scope.Roots.Length);
        return Modeling.Cockpit.Channels.IdeHealth.classifyDebug(
            snapshot.HasActiveSession,
            snapshot.IsExecutionStopped,
            snapshot.StackFrames.Length,
            variableCount);
    }

    public string Summarize(in DebugSessionSnapshot snapshot) => Classify(snapshot) switch
    {
        DebugHealthStatus.DebugPaused p => $"paused · frames {p.frameCount}, vars {p.variableCount}",
        var s when s.IsDebugRunning => "running…",
        _ => "idle",
    };
}
