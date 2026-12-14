namespace Subcore.Core.Patching;

public static class ConflictRiskKinds
{
    public const string SkippingPrefix = "skipping_prefix";
    public const string MultipleTranspilers = "multiple_transpilers";
    public const string UncheckedReferenceBinding = "unchecked_reference_binding";
}

public sealed record ConflictPatchEntry(
    string ModPackageId,
    string AssemblyName,
    string PatchClassFullName,
    string PatchMethodName,
    HarmonyPatchKind Kind,
    int Priority,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    bool? CanPrefixSkipOriginal,
    bool IsUncheckedReferenceBinding,
    bool IsInfixInnerTarget,
    string? InfixTargetDescription);

public sealed record ConflictRisk(
    string Kind,
    string Severity,
    string Message);

public sealed record MethodConflictItem(
    string TargetKey,
    string TargetDisplay,
    string? ResolvedMemberId,
    string? TargetAssembly,
    IReadOnlyList<ConflictPatchEntry> ModPatches,
    IReadOnlyList<ConflictPatchEntry> OtherPatches,
    IReadOnlyList<ConflictRisk> Risks);

public sealed record HotPatchedMethodItem(
    string TargetKey,
    string TargetDisplay,
    string? ResolvedMemberId,
    string? TargetAssembly,
    int ModCount,
    int PatchCount,
    int SkippingPrefixCount,
    int TranspilerCount,
    IReadOnlyList<ConflictPatchEntry> Patches,
    IReadOnlyList<ConflictRisk> Risks);

public sealed record HarmonyConflictReport(
    bool Ok,
    string BuildKey,
    bool AllMode,
    string? TargetMod,
    int InstalledModsScanned,
    int InstalledAssembliesScanned,
    int TargetModPatchCount,
    int ConflictingMethodCount,
    int HighRiskCount,
    int LeftOut,
    IReadOnlyList<MethodConflictItem> Conflicts,
    IReadOnlyList<HotPatchedMethodItem> HotMethods,
    IReadOnlyList<string> Warnings,
    string? Hint,
    string? Error);
