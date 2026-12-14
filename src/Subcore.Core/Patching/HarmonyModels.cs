namespace Subcore.Core.Patching;

public enum HarmonyPatchKind
{
    Prefix,
    Postfix,
    Transpiler,
    Finalizer,
    ReversePatch,
    InnerPrefix,
    InnerPostfix,
    InnerFinalizer,
    Unknown
}

public enum HarmonyMethodKind
{
    Normal = 0,
    Getter = 1,
    Setter = 2,
    Constructor = 3,
    StaticConstructor = 4,
    Enumerator = 5,
    Async = 6,
    Other = 99
}

public enum PatchCheckStatus
{
    Ok,
    NotFound,
    Ambiguous,
    SignatureMismatch,
    Warning,
    DynamicTarget
}

public sealed record PatchParamInfo(
    string Name,
    string TypeFullName,
    string TypeShortName,
    bool IsByRef,
    bool IsOut,
    bool IsIn,
    bool IsValueType,
    bool IsInterface,
    bool IsObject,
    bool IsOuterInfixParam);

public sealed record DiscoveredHarmonyPatch(
    string ModPackageId,
    string AssemblyName,
    string AssemblyPath,
    string PatchClassFullName,
    string PatchMethodName,
    string PatchMethodId,
    HarmonyPatchKind Kind,
    string? TargetTypeFullName,
    string? TargetMethodName,
    HarmonyMethodKind TargetMethodKind,
    IReadOnlyList<string>? TargetArgumentTypes,
    int Priority,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    string? Category,
    bool IsUncheckedReferenceBinding,
    bool HasPrepare,
    bool HasDynamicTargetMethod,
    bool? CanPrefixSkipOriginal,
    bool IsManualPatch,
    string? ManualPatchCallerId,
    string? InfixTargetDescription,
    string PatchReturnTypeFullName,
    IReadOnlyList<PatchParamInfo> Parameters);

public sealed record ObsoleteHarmonyApiCall(
    string AssemblyName,
    string CallerMethodId,
    string CalledApi,
    string Recommendation);

public sealed record AssemblyPatchScan(
    string ModPackageId,
    string AssemblyName,
    string AssemblyPath,
    IReadOnlyList<DiscoveredHarmonyPatch> Patches,
    IReadOnlyList<ObsoleteHarmonyApiCall> ObsoleteApiCalls,
    IReadOnlyList<string> Warnings);

public sealed record PatchCheckItem(
    DiscoveredHarmonyPatch Patch,
    PatchCheckStatus Status,
    string? ResolvedTargetId,
    string? ResolvedTargetSignature,
    string? TargetAssembly,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    string SummaryLine);

public sealed record PatchCheckReport(
    bool Ok,
    string BuildKey,
    string TargetMod,
    int TotalPatches,
    int OkCount,
    int ErrorCount,
    int WarningCount,
    int DynamicCount,
    IReadOnlyList<PatchCheckItem> Items,
    IReadOnlyList<ObsoleteHarmonyApiCall> ObsoleteApiCalls,
    IReadOnlyList<string> ScanWarnings);
