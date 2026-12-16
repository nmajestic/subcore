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

        On, because the user asked for it: always split work across subagents, up to {parallel.MaxAgents} subagents at once, for small tasks as well as big ones.

        - First list the parts (research, code, XML, art, docs, tests, review), then start every part that is ready in one message. Wait only for a result the next part needs.
        - Read-only roles may overlap freely. Give each writing subagent its own files, never shared ones.
        - One at a time: build, deploy, launch, and scenario runs.
        - Do a part yourself only when it is a single step that cannot be split. When all parts are back, check them together.
        - If you are a subagent, do your part yourself and start no others.

        """.ReplaceLineEndings("\n");

    /// <summary>The short form for a repo's <c>AGENTS.md</c>, which has little room.</summary>
    public static string RepoLine(ResolvedParallelWork parallel) => !parallel.Enabled
        ? Summary(parallel)
        : $"Parallel work: on. Always split work, small tasks too, across up to {parallel.MaxAgents} subagents at once, each writing only its own files; build, deploy, launch, and run scenarios one at a time.";

    public static string Summary(ResolvedParallelWork parallel) => !parallel.Enabled
        ? "Parallel work: off. Run subagents one at a time."
        : $"Parallel work: on. The user asked for this: always split work across up to {parallel.MaxAgents} subagents at once, for small tasks too. List the parts (research, code, XML, art, docs, tests, review) and start every ready part in one message; do only single steps yourself. Each writer gets its own files; build, deploy, launch, and run scenarios one at a time. If you are a subagent, do your part yourself.";
}
