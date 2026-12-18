namespace Subcore.Core.Diff;

public enum CodeChangeKind
{
    Added,
    Removed,
    Renamed,
    SignatureChanged,
    BodyChanged
}

public sealed record CodeDiffRequest(
    string? NamespaceFilter = null,
    string? TypeFilter = null,
    bool OnlyModTouched = false,
    bool IncludeDetails = false,
    bool IncludeSourceDiff = false,
    int Limit = 50,
    string? ModsSymbolsDbPath = null,
    bool Unbounded = false);

public sealed record NamespaceDiffCount(
    string Namespace,
    int TypesAdded,
    int TypesRemoved,
    int TypesRenamed,
    int MembersAdded,
    int MembersRemoved,
    int MembersRenamed,
    int SignatureChanged,
    int BodyChanged);

public sealed record TypeDiffItem(
    CodeChangeKind Kind,
    string? OldId,
    string? NewId,
    string FullName,
    string? NewFullName,
    string Namespace,
    string TypeKind,
    string Assembly);

public sealed record MemberDiffItem(
    CodeChangeKind Kind,
    string? OldId,
    string? NewId,
    string TypeFullName,
    string Namespace,
    string MemberKind,
    string? OldSignature,
    string? NewSignature,
    string? OldIlHash,
    string? NewIlHash,
    string? SourceDiff);

public sealed record CodeDiffResult(
    bool Ok,
    string OldBuildKey,
    string NewBuildKey,
    int TotalTypeChanges,
    int TotalMemberChanges,
    IReadOnlyList<NamespaceDiffCount> ByNamespace,
    IReadOnlyList<TypeDiffItem> TypeChanges,
    IReadOnlyList<MemberDiffItem> MemberChanges,
    int LeftOut,
    string? Hint,
    string? Error);
