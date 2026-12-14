namespace Subcore.Core.Build;

public enum StepStatus
{
    Passed,
    Skipped,
    Failed,
}

/// <summary>The outcome of one step, such as building or testing.</summary>
/// <param name="Detail">A few words on what was done, or why the step was skipped.</param>
/// <param name="Output">What went wrong. Null when the step's output already went to the console.</param>
public sealed record StepResult(string Name, StepStatus Status, string? Detail = null, string? Output = null)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Failed => Status == StepStatus.Failed;
}
