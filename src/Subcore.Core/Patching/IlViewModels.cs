namespace Subcore.Core.Patching;

/// <summary>Decoded local variable slot for a method IL body.</summary>
public sealed record IlLocalInfo(int Index, string TypeName, string FullTypeName);

/// <summary>Single decoded IL instruction with human-readable operands and optional C# mapping.</summary>
public sealed record IlInstructionLine(
    int Index,
    int ByteOffset,
    string OffsetHex,
    string OpCode,
    string? Operand,
    string? Label,
    string? BranchTargetLabel,
    string? MemberDocId,
    string? PropertyName,
    bool? IsPropertySetter,
    int? CSharpLine,
    string? CSharpSourceText,
    string Formatted);

/// <summary>Matched IL instruction span with surrounding context lines.</summary>
public sealed record IlMatchWindow(
    int MatchIndex,
    int StartInstructionIndex,
    int EndInstructionIndex,
    int StartOffset,
    int EndOffset,
    int? CSharpLine,
    IReadOnlyList<IlInstructionLine> Instructions);

/// <summary>Query options for <see cref="CompactIlReader.Read"/>.</summary>
public sealed record IlViewRequest(
    string Target,
    int? StartOffset = null,
    int? EndOffset = null,
    int? StartIndex = null,
    int? EndIndex = null,
    int? CSharpLine = null,
    string? Search = null,
    int Context = 5,
    int Limit = 80,
    bool IncludeMods = false,
    bool FollowStateMachine = false);

/// <summary>Compact IL view result returned by <see cref="CompactIlReader.Read"/>.</summary>
public sealed record IlViewResult(
    bool Ok,
    string BuildKey,
    string Target,
    string? MemberId,
    string? Signature,
    string? AssemblyName,
    string? SourceFile,
    int? StartLine,
    int? EndLine,
    bool IsStateMachineBody,
    string? StateMachineNote,
    IReadOnlyList<IlLocalInfo> Locals,
    int TotalInstructions,
    int LeftOut,
    IReadOnlyList<IlInstructionLine> Instructions,
    IReadOnlyList<IlMatchWindow>? Matches,
    string? Hint,
    string? Error,
    IReadOnlyList<string>? AmbiguousMatches = null);
