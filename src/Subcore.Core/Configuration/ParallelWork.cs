namespace Subcore.Core.Configuration;

public sealed record ParallelConfig
{
    public bool? Enabled { get; init; }

    public int? MaxAgents { get; init; }
}

public sealed record ResolvedParallelWork(bool Enabled, int MaxAgents);

/// <summary>The instructions that make an assistant split work across helpers without being asked.</summary>
public static class ParallelWork
{
    public const int MinAgents = 2;
    public const int MaxAgentsLimit = 16;
    public const int DefaultMaxAgents = 4;

    public static ResolvedParallelWork Resolve(ParallelConfig? global, ParallelConfig? mod = null) =>
        new(
            mod?.Enabled ?? global?.Enabled ?? false,
            mod?.MaxAgents ?? global?.MaxAgents ?? DefaultMaxAgents);

    public static void Validate(ParallelConfig? config, string sourceLabel)
    {
        if (config?.MaxAgents is < MinAgents or > MaxAgentsLimit)
        {
            throw new SubcoreException(
                $"Invalid parallel max_agents '{config.MaxAgents}' in {sourceLabel}. Must be {MinAgents} to {MaxAgentsLimit}.");
        }
    }

    public static string RulesSection(ResolvedParallelWork parallel) => !parallel.Enabled
        ? string.Empty
        : $"""

        ## Parallel Work

        On: without being asked, split work into independent parts and run up to {parallel.MaxAgents} subagents at once.

        - Start every part that is ready together; wait only for a result the next part needs.
        - Read-only roles may overlap freely. Give each writing subagent its own files, never shared ones.
        - One at a time: build, deploy, launch, and scenario runs.
        - Do small tasks yourself. When all parts are back, check them together.

        """.ReplaceLineEndings("\n");

    public static string Summary(ResolvedParallelWork parallel) => !parallel.Enabled
        ? "Parallel work: off. Run subagents one at a time."
        : $"Parallel work: on. Without being asked, split independent work across up to {parallel.MaxAgents} subagents at once, each writing only its own files; build, deploy, launch, and run scenarios one at a time.";
}
