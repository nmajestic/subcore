namespace Subcore.Core.Patching;

public enum TranspileMatchStatus
{
    UniqueMatch,
    NoMatch,
    AmbiguousMatch,
    Error
}

public sealed record TranspileMatchRequest(
    string Target,
    string Pattern,
    int Context = 3,
    bool IncludeMods = false,
    bool FollowStateMachine = false);

public sealed record TranspileMatchResult(
    bool Ok,
    string BuildKey,
    string Target,
    string? MemberId,
    string? Signature,
    string Pattern,
    TranspileMatchStatus Status,
    int MatchCount,
    IReadOnlyList<IlMatchWindow> Matches,
    string? CodeMatcherSnippet,
    string? Hint,
    string? Error,
    IReadOnlyList<string>? AmbiguousMatches = null);

public sealed record TranspilerDryRunRequest(
    string TargetAssemblyPath,
    int TargetMetadataToken,
    string ModAssemblyPath,
    string TranspilerTypeFullName,
    string TranspilerMethodName,
    string? GameDir = null,
    IReadOnlyList<string>? AdditionalSearchDirs = null,
    int TimeoutSeconds = 15);

public sealed record TranspilerDryRunResult(
    bool Ok,
    string TargetSignature,
    string TranspilerFullName,
    int OriginalInstructionCount,
    int ResultInstructionCount,
    int ChangedInstructionCount,
    int? FirstChangedIndex,
    IReadOnlyList<string> DiffSummary,
    IReadOnlyList<string> ValidationErrors,
    string? ExceptionType,
    string? Error);
