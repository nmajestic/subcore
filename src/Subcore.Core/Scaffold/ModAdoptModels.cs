using Subcore.Core.Configuration;

namespace Subcore.Core.Scaffold;

public sealed record AdoptPlanItem(string RelativePath, string Classification, string Reason);

public sealed record ModAdoptRequest(
    string RepoRoot,
    bool DryRun = true,
    bool Confirm = false,
    bool WipeUnknown = false,
    IReadOnlyList<string>? KeepPaths = null,
    string BranchName = "subcore/adopt",
    string RimWorldRefVersion = "1.7.5028",
    string HarmonyRefVersion = "3.0.0-rc.11",
    bool T3 = false,
    ModelsConfig? GlobalModels = null);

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
