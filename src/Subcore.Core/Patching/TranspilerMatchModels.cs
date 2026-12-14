namespace Subcore.Core.Patching;

/// <summary>Outcome of matching an IL pattern against a target method.</summary>
public enum TranspileMatchStatus
{
    UniqueMatch,
    NoMatch,
    AmbiguousMatch,
    Error
}

/// <summary>Input parameters for <see cref="TranspilerMatchService.MatchPattern"/>.</summary>
public sealed record TranspileMatchRequest(
    string Target,
    string Pattern,
    int Context = 3,
    bool IncludeMods = false,
    bool FollowStateMachine = false);

/// <summary>Result of matching an IL pattern against a target method.</summary>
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

/// <summary>Request sent to the isolated child-process transpiler dry-runner.</summary>
public sealed record TranspilerDryRunRequest(
    string TargetAssemblyPath,
    int TargetMetadataToken,
    string ModAssemblyPath,
    string TranspilerTypeFullName,
    string TranspilerMethodName,
    string? GameDir = null,
    IReadOnlyList<string>? AdditionalSearchDirs = null,
    int TimeoutSeconds = 15);

/// <summary>Result returned by the isolated child-process transpiler dry-runner.</summary>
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
