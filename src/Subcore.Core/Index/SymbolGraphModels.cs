namespace Subcore.Core.Index;

public static class TypeKinds
{
    public const string Class = "class";
    public const string Struct = "struct";
    public const string Interface = "interface";
    public const string Enum = "enum";
    public const string Delegate = "delegate";
}

public static class MemberKinds
{
    public const string Method = "method";
    public const string Constructor = "constructor";
    public const string Field = "field";
    public const string Property = "property";
    public const string Event = "event";
}

public static class EdgeKinds
{
    public const string Call = "call";
    public const string CallVirt = "callvirt";
    public const string Delegate = "delegate";
    public const string Override = "override";
    public const string Implements = "implements";
    public const string FieldRead = "field_read";
    public const string FieldWrite = "field_write";
    public const string TypeRef = "type_ref";
}

public sealed record AssemblyRow(
    string Name,
    string Version,
    string Mvid,
    string Sha256,
    string Path,
    string? ModPackageId,
    DateTimeOffset IndexedAt);

public sealed record TypeRow(
    string Id,
    string Assembly,
    string Namespace,
    string Name,
    string FullName,
    string Kind,
    string Accessibility,
    bool IsAbstract,
    bool IsSealed,
    bool IsStatic,
    string? BaseTypeId,
    string GenericParamsJson,
    string? DeclaringTypeId,
    int MetadataToken,
    string? SourceFile,
    int? StartLine,
    int? EndLine);

public sealed record MemberRow(
    string Id,
    string TypeId,
    string Assembly,
    string Kind,
    string Name,
    string Signature,
    string? ReturnTypeId,
    string? ReturnTypeName,
    string Accessibility,
    bool IsStatic,
    bool IsVirtual,
    bool IsOverride,
    bool IsAbstract,
    int MetadataToken,
    string? IlHash,
    string? SourceFile,
    int? StartLine,
    int? EndLine);

public sealed record EdgeRow(
    string SourceId,
    string TargetId,
    string Kind,
    string? ViaCompilerGenerated);

public sealed record AttributeRow(
    string TargetId,
    string TargetKind,
    string AttributeTypeId,
    string ArgumentsJson);

public sealed record SequencePointRow(
    string MemberId,
    int IlOffset,
    int IlEndOffset,
    int StartLine,
    int EndLine,
    int StartCol,
    int EndCol);

public sealed record SourceIndexHandle(
    string BuildKey,
    string SymbolsDbPath,
    string SourceDir,
    string? ModsSymbolsDbPath,
    Func<string, string?>? EnsureTypeDecompiled,
    IReadOnlyList<string>? Warnings = null);

public interface ISourceIndexProvider
{
    SourceIndexHandle EnsureReady(
        string? buildKey = null,
        bool includeMods = false,
        CancellationToken cancellationToken = default);

    bool IsBuildIndexed(string? buildKey = null);
}
