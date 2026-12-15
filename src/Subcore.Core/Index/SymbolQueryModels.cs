namespace Subcore.Core.Index;

/// <summary>Supported query actions for <see cref="SymbolQueryService"/>.</summary>
public static class SourceQueryActions
{
    public const string Find = "find";
    public const string Type = "type";
    public const string Callers = "callers";
    public const string Callees = "callees";
    public const string Refs = "refs";
    public const string Overrides = "overrides";
    public const string Subtypes = "subtypes";
    public const string Source = "source";

    public static readonly IReadOnlyList<string> All =
        [Find, Type, Callers, Callees, Refs, Overrides, Subtypes, Source];
}

/// <summary>Input parameters for a read-only symbol graph query.</summary>
public sealed record SourceQueryRequest(
    string Action,
    string Target,
    string? Kind = null,
    string? NamespaceFilter = null,
    int Depth = 1,
    int Limit = 30,
    int? StartLine = null,
    int? EndLine = null,
    bool WholeType = false,
    bool IncludeMods = false);

/// <summary>Compact outline of a single type and its capped member list.</summary>
public sealed record TypeOutlineResult(
    string Id,
    string FullName,
    string Assembly,
    string Kind,
    string Accessibility,
    string? BaseType,
    IReadOnlyList<string> Interfaces,
    IReadOnlyList<string> Attributes,
    string? Location,
    IReadOnlyList<string> Members,
    int TotalMembers,
    int LeftOut);

/// <summary>Decompiled C# source slice for a member or explicitly requested type range.</summary>
public sealed record MemberSourceResult(
    string TargetId,
    string TargetName,
    string SourceFile,
    int StartLine,
    int EndLine,
    int TotalLines,
    bool Truncated,
    string Code);

/// <summary>Unified response returned by <see cref="SymbolQueryService.Query"/>.</summary>
public sealed record SourceQueryResult(
    bool Ok,
    string Action,
    string Query,
    string BuildKey,
    string? ResolvedTarget,
    IReadOnlyList<string> Results,
    int Total,
    int LeftOut,
    string? Hint,
    string? Error = null,
    bool Ambiguous = false,
    TypeOutlineResult? Outline = null,
    MemberSourceResult? Source = null,
    string? Breakdown = null,
    IReadOnlyList<SourceQueryResult>? Batches = null);
