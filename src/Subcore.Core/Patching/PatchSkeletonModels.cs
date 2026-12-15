namespace Subcore.Core.Patching;

public static class SkeletonPatchKinds
{
    public const string Prefix = "prefix";
    public const string Postfix = "postfix";
    public const string Transpiler = "transpiler";
    public const string Finalizer = "finalizer";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Prefix,
        Postfix,
        Transpiler,
        Finalizer
    };
}

public sealed record PatchSkeletonRequest(
    string Target,
    string PatchKind = SkeletonPatchKinds.Postfix,
    string? Namespace = null,
    string? ClassName = null,
    string? ModRoot = null,
    IReadOnlyList<string>? IncludeParams = null,
    IReadOnlyList<string>? PrivateFields = null,
    bool IncludeState = false,
    string? GenericTypeArgs = null,
    IReadOnlyList<string>? OtherPatchingMods = null,
    bool IncludeMods = false);

public sealed record PatchSkeletonResult(
    bool Ok,
    string BuildKey,
    string Target,
    string PatchKind,
    string? ResolvedMemberId,
    string? ResolvedSignature,
    string? TargetAssembly,
    string? SuggestedFileName,
    string? Code,
    string? BootstrapSnippet,
    IReadOnlyList<string> Warnings,
    string? Error,
    IReadOnlyList<string>? AmbiguousMatches = null);
