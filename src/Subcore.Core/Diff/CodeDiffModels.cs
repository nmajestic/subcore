namespace Subcore.Core.Diff;

/// <summary>Classification of a symbol change between two indexed builds.</summary>
public enum CodeChangeKind
{
    Added,
    Removed,
    Renamed,
    SignatureChanged,
    BodyChanged
}

/// <summary>Options controlling a code diff between two indexed game builds.</summary>
public sealed record CodeDiffRequest(
    string? NamespaceFilter = null,
    string? TypeFilter = null,
    bool OnlyModTouched = false,
    bool IncludeDetails = false,
    bool IncludeSourceDiff = false,
    int Limit = 50,
    string? ModsSymbolsDbPath = null);

/// <summary>Per-namespace summary counts of type and member changes.</summary>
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

/// <summary>Detailed diff entry for a single type.</summary>
public sealed record TypeDiffItem(
    CodeChangeKind Kind,
    string? OldId,
    string? NewId,
    string FullName,
    string? NewFullName,
    string Namespace,
    string TypeKind,
    string Assembly);

/// <summary>Detailed diff entry for a single member.</summary>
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

/// <summary>Structured result of comparing two indexed builds.</summary>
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
