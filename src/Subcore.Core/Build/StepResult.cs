namespace Subcore.Core.Build;

public enum StepStatus
{
    Passed,
    Skipped,
    Failed,
}

public sealed record StepResult(string Name, StepStatus Status, string? Detail = null, string? Output = null)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Failed => Status == StepStatus.Failed;
}
