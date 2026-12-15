using Subcore.Core.Link;

namespace Subcore.Core.Scenarios;

public sealed record ScenarioStep(string Type, IReadOnlyDictionary<string, string> Params, int Line = 0);

public sealed record ScenarioAssertion(
    string Metric,
    string? Target,
    double? EqualTo,
    double? Min,
    double? Max,
    string? StringEquals,
    string? Contains,
    string? Label,
    int Line = 0);

public sealed record ScenarioDefinition(
    string Name,
    string? SourcePath,
    string Seed,
    int Repeat,
    IReadOnlyList<string> Seeds,
    int MapSize,
    string? Storyteller,
    string? Difficulty,
    IReadOnlyList<string> Mods,
    bool FastMode,
    bool StorytellerOnlyMode,
    bool AllowErrors,
    int MaxWallSeconds,
    int RunTicks,
    double RunDays,
    IReadOnlyList<ScenarioStep> Setup,
    IReadOnlyList<ScenarioAssertion> Assertions)
{
    public const int TicksPerDay = 60_000;

    public int EffectiveRunTicks => RunTicks > 0 ? RunTicks : (int)Math.Round(RunDays * TicksPerDay);

    public IReadOnlyList<string> ExpandSeeds()
    {
        if (Seeds.Count > 0)
        {
            return Seeds;
        }

        if (Repeat <= 1)
        {
            return [Seed];
        }

        var expanded = new List<string>(Repeat) { Seed };
        for (var i = 2; i <= Repeat; i++)
        {
            expanded.Add($"{Seed}-{i}");
        }

        return expanded;
    }
}

public sealed record ScenarioGameSnapshot(
    string Seed,
    string ProgramState,
    int TicksElapsed,
    double DaysElapsed,
    int ColonistCount,
    double Wealth,
    double MeanTps,
    double MinTps,
    int LogErrorCount,
    int LogWarningCount,
    IReadOnlyDictionary<string, int> PawnCountsByFilter,
    IReadOnlyDictionary<string, int> ThingCountsByDef,
    IReadOnlyDictionary<string, int> IncidentCountsByDef,
    IReadOnlyDictionary<string, string> DefFieldValues,
    IReadOnlyList<string> RecentErrors,
    MethodProfileResult? MethodProfile = null);

public sealed record ScenarioAssertionResult(
    bool Passed,
    string Metric,
    string? Target,
    string Expected,
    string Actual,
    string? Label,
    string Summary);

public sealed record ScenarioSeedResult(
    string Seed,
    bool Passed,
    double WallSeconds,
    int TicksElapsed,
    double DaysElapsed,
    double MeanTps,
    int LogErrors,
    IReadOnlyList<ScenarioAssertionResult> Assertions,
    IReadOnlyDictionary<string, object?> KeyNumbers,
    string? Error);

public sealed record ScenarioRunReport(
    bool Ok,
    string ScenarioName,
    string? SourcePath,
    double TotalWallSeconds,
    int SeedsRun,
    int SeedsPassed,
    int SeedsFailed,
    IReadOnlyList<ScenarioSeedResult> Runs,
    string? Error);
