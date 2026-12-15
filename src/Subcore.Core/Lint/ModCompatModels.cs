using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Core.Lint;

/// <summary>A named modlist profile evaluated during cross-mod compatibility checks.</summary>
public sealed record CompatProfileSpec(
    string Name,
    IReadOnlyList<string> PackageIds,
    bool IsBuiltIn = false);

/// <summary>A deduplicated compatibility finding shared across one or more profiles.</summary>
public sealed record CompatIssue(
    LintSeverity Severity,
    string Area,
    string Code,
    string Message,
    IReadOnlyList<string> Profiles,
    string? File = null,
    int? Line = null,
    string? FixHint = null);

/// <summary>Per-profile summary row in the compatibility matrix.</summary>
public sealed record CompatProfileSummary(
    string Profile,
    bool Ok,
    IReadOnlyList<string> ActivePackageIds,
    IReadOnlyList<string> ActiveFolders,
    int ActiveDefCount,
    int GatedDefCount,
    int LayoutErrorCount,
    int DefErrorCount,
    int PatchFileCount,
    int PatchOperationCount,
    int PatchErrorCount,
    bool HarmonyChecked,
    int HarmonyPatchCount,
    int HarmonyErrorCount,
    int HarmonyConflictCount,
    int ErrorCount,
    int WarningCount);

/// <summary>Options controlling cross-mod compatibility matrix analysis.</summary>
public sealed record ModCompatOptions(
    IReadOnlyList<string>? Profiles = null,
    SubcoreConfig? Config = null,
    string? GameDir = null,
    SourceIndexHandle? SourceIndex = null,
    DefDatabaseHandle? DefDatabase = null,
    IPatchApplicator? PatchApplicator = null,
    string TargetVersion = "1.7",
    IReadOnlyDictionary<string, IReadOnlyList<string>>? CustomProfiles = null,
    IReadOnlyDictionary<string, string>? ModNamesByPackageId = null,
    IReadOnlyList<RawDefRow>? ExtraBaseDefs = null,
    IReadOnlyList<DefPatchFileRow>? ExtraBasePatches = null,
    IReadOnlyList<(string ModPackageId, string AssemblyPath)>? OtherModAssemblies = null);

/// <summary>Complete deduplicated compatibility matrix report across requested profiles.</summary>
public sealed record ModCompatReport(
    bool Ok,
    string ModRoot,
    string PackageId,
    string ModName,
    int ProfileCount,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<CompatProfileSummary> Profiles,
    IReadOnlyList<CompatIssue> Issues);
