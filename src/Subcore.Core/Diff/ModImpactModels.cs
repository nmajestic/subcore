namespace Subcore.Core.Diff;

public enum ModImpactSeverity
{
    Broken,
    AtRisk,
    ProbablyFine
}

public sealed record ModImpactItem(
    ModImpactSeverity Severity,
    string Category,
    string ModSymbolOrFile,
    string GameTarget,
    string Reason,
    string FixHint);

public sealed record ModImpactReport(
    bool Ok,
    string ModRoot,
    string PackageId,
    string OldBuildKey,
    string NewBuildKey,
    ModImpactSeverity OverallStatus,
    int BrokenCount,
    int AtRiskCount,
    IReadOnlyList<ModImpactItem> Items,
    string? Error);

public sealed record AllModsImpactReport(
    bool Ok,
    string OldBuildKey,
    string NewBuildKey,
    int ModsAnalyzed,
    int BrokenMods,
    int AtRiskMods,
    int FineMods,
    IReadOnlyList<ModImpactReport> Mods);
