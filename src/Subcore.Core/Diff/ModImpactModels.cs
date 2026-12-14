namespace Subcore.Core.Diff;

/// <summary>Classification of how a game update affects a mod or individual mod symbol/file.</summary>
public enum ModImpactSeverity
{
    Broken,
    AtRisk,
    ProbablyFine
}

/// <summary>Single impact finding for a mod against a game update.</summary>
public sealed record ModImpactItem(
    ModImpactSeverity Severity,
    string Category,
    string ModSymbolOrFile,
    string GameTarget,
    string Reason,
    string FixHint);

/// <summary>Structured impact report for a single mod across two indexed game builds.</summary>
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

/// <summary>Aggregated impact report for all project mods across two indexed game builds.</summary>
public sealed record AllModsImpactReport(
    bool Ok,
    string OldBuildKey,
    string NewBuildKey,
    int ModsAnalyzed,
    int BrokenMods,
    int AtRiskMods,
    int FineMods,
    IReadOnlyList<ModImpactReport> Mods);
