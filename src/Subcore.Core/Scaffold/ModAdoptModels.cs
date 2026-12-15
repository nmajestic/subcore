namespace Subcore.Core.Scaffold;

/// <summary>Classification of a single top-level entry in a mod repository during adoption.</summary>
/// <param name="RelativePath">Path relative to the repository root.</param>
/// <param name="Classification">One of <c>keep</c>, <c>wipe_known</c>, <c>unknown_kept</c>, or <c>unknown_wipe</c>.</param>
/// <param name="Reason">Human-readable reason for the classification.</param>
public sealed record AdoptPlanItem(string RelativePath, string Classification, string Reason);

/// <summary>Parameters for adopting an existing RimWorld mod repository into Subcore.</summary>
public sealed record ModAdoptRequest(
    string RepoRoot,
    bool DryRun = true,
    bool Confirm = false,
    bool WipeUnknown = false,
    IReadOnlyList<string>? KeepPaths = null,
    string BranchName = "subcore/adopt",
    string RimWorldRefVersion = "1.7.5028",
    string HarmonyRefVersion = "3.0.0-rc.11",
    bool T3 = false);

/// <summary>Outcome of a <see cref="ModAdoptService.Adopt"/> run.</summary>
public sealed record ModAdoptResult(
    bool Ok,
    string RepoRoot,
    string? PackageId,
    bool DryRun,
    string? BranchName,
    IReadOnlyList<AdoptPlanItem> Plan,
    IReadOnlyList<string> DeletedPaths,
    IReadOnlyList<string> UnknownTopLevelItems,
    IReadOnlyList<string> RegeneratedFiles,
    IReadOnlyList<string> Warnings,
    string? Error);
