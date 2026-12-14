using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

/// <summary>
/// Provides Harmony 3.0 transpiler pattern verification, <c>CodeMatcher</c> snippet generation,
/// and isolated child-process transpiler dry-running.
/// </summary>
public static class TranspilerMatchService
{
    private static readonly HashSet<string> BranchOpCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "br", "br.s",
        "brfalse", "brfalse.s",
        "brtrue", "brtrue.s",
        "beq", "beq.s",
        "bne.un", "bne.un.s",
        "bge", "bge.s",
        "bgt", "bgt.s",
        "ble", "ble.s",
        "blt", "blt.s",
        "bge.un", "bge.un.s",
        "bgt.un", "bgt.un.s",
        "ble.un", "ble.un.s",
        "blt.un", "blt.un.s",
        "leave", "leave.s"
    };

    /// <summary>
    /// Searches a target method's full IL body for <see cref="TranspileMatchRequest.Pattern"/>,
    /// requiring a unique match and generating a Harmony 3.0 <c>CodeMatcher</c> snippet when unique.
    /// </summary>
    public static TranspileMatchResult MatchPattern(
        SourceIndexHandle handle,
        TranspileMatchRequest request,
        AssemblyRedirects? redirects = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Target))
        {
            return new TranspileMatchResult(
                Ok: false,
                BuildKey: handle.BuildKey,
                Target: request.Target,
                MemberId: null,
                Signature: null,
                Pattern: request.Pattern,
                Status: TranspileMatchStatus.Error,
                MatchCount: 0,
                Matches: [],
                CodeMatcherSnippet: null,
                Hint: null,
                Error: "Target method is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Pattern))
        {
            return new TranspileMatchResult(
                Ok: false,
                BuildKey: handle.BuildKey,
                Target: request.Target,
                MemberId: null,
                Signature: null,
                Pattern: request.Pattern,
                Status: TranspileMatchStatus.Error,
                MatchCount: 0,
                Matches: [],
                CodeMatcherSnippet: null,
                Hint: null,
                Error: "IL search pattern is required.");
        }

        var view = CompactIlReader.Read(
            handle,
            new IlViewRequest(
                Target: request.Target,
                Search: request.Pattern,
                Context: request.Context,
                Limit: CompactIlReader.MaxLimit,
                IncludeMods: request.IncludeMods,
                FollowStateMachine: request.FollowStateMachine),
            redirects);

        if (!view.Ok)
        {
            return new TranspileMatchResult(
                Ok: false,
                BuildKey: view.BuildKey,
                Target: request.Target,
                MemberId: view.MemberId,
                Signature: view.Signature,
                Pattern: request.Pattern,
                Status: TranspileMatchStatus.Error,
                MatchCount: 0,
                Matches: [],
                CodeMatcherSnippet: null,
                Hint: view.Hint,
                Error: view.Error,
                AmbiguousMatches: view.AmbiguousMatches);
        }

        var matches = view.Matches ?? [];
        if (matches.Count == 0)
        {
            return new TranspileMatchResult(
                Ok: false,
                BuildKey: view.BuildKey,
                Target: request.Target,
                MemberId: view.MemberId,
                Signature: view.Signature,
                Pattern: request.Pattern,
                Status: TranspileMatchStatus.NoMatch,
                MatchCount: 0,
                Matches: [],
                CodeMatcherSnippet: null,
                Hint: "Pattern matched 0 times. Inspect compact IL around the target C# line and relax or fix the opcode/operand.",
                Error: null);
        }

        if (matches.Count == 1)
        {
            var snippet = GenerateCodeMatcherSnippet(matches[0], view.Signature ?? request.Target);
            return new TranspileMatchResult(
                Ok: true,
                BuildKey: view.BuildKey,
                Target: request.Target,
                MemberId: view.MemberId,
                Signature: view.Signature,
                Pattern: request.Pattern,
                Status: TranspileMatchStatus.UniqueMatch,
                MatchCount: 1,
                Matches: matches,
                CodeMatcherSnippet: snippet,
                Hint: null,
                Error: null);
        }

        var offsetList = string.Join(", ", matches.Select(m => $"IL_{m.StartOffset:X4}"));
        return new TranspileMatchResult(
            Ok: false,
            BuildKey: view.BuildKey,
            Target: request.Target,
            MemberId: view.MemberId,
            Signature: view.Signature,
            Pattern: request.Pattern,
            Status: TranspileMatchStatus.AmbiguousMatch,
            MatchCount: matches.Count,
            Matches: matches,
            CodeMatcherSnippet: null,
            Hint: $"Pattern matched {matches.Count} times (IL offsets: {offsetList}). Add 1-2 neighboring instructions before or after to anchor a unique match.",
            Error: null);
    }

    /// <summary>
    /// Formats a <see cref="TranspileMatchResult"/> into a concise, agent-readable summary.
    /// </summary>
    public static string FormatMatchResult(TranspileMatchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        var statusLabel = result.Status switch
        {
            TranspileMatchStatus.UniqueMatch => "UNIQUE MATCH (1)",
            TranspileMatchStatus.NoMatch => "NO MATCH (0)",
            TranspileMatchStatus.AmbiguousMatch => $"AMBIGUOUS MATCH ({result.MatchCount})",
            _ => "ERROR"
        };

        sb.Append("Status: ").AppendLine(statusLabel);
        if (!string.IsNullOrWhiteSpace(result.Signature))
            sb.Append("Method: ").AppendLine(result.Signature);
        else
            sb.Append("Target: ").AppendLine(result.Target);

        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            sb.Append("Error: ").AppendLine(result.Error);
            if (result.AmbiguousMatches is { Count: > 0 })
            {
                sb.AppendLine("Candidates:");
                foreach (var candidate in result.AmbiguousMatches)
                    sb.Append("  - ").AppendLine(candidate);
            }

            return sb.ToString().TrimEnd();
        }

        foreach (var match in result.Matches)
        {
            var linePart = match.CSharpLine is { } ln ? $", line {ln}" : string.Empty;
            sb.Append("--- Match #")
                .Append(match.MatchIndex)
                .Append(" (IL_")
                .Append(match.StartOffset.ToString("X4", CultureInfo.InvariantCulture))
                .Append("..IL_")
                .Append(match.EndOffset.ToString("X4", CultureInfo.InvariantCulture))
                .Append(linePart)
                .AppendLine(") ---");

            foreach (var instr in match.Instructions)
            {
                var marker = instr.Index >= match.StartInstructionIndex && instr.Index <= match.EndInstructionIndex
                    ? ">"
                    : " ";
                sb.Append(marker).Append(' ').AppendLine(instr.Formatted);
            }
        }

        if (!string.IsNullOrWhiteSpace(result.Hint))
            sb.Append("Hint: ").AppendLine(result.Hint);

        if (!string.IsNullOrWhiteSpace(result.CodeMatcherSnippet))
        {
            sb.AppendLine();
            sb.AppendLine("CodeMatcher snippet:");
            sb.AppendLine(result.CodeMatcherSnippet);
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Resolves <paramref name="target"/> in the symbol index and dry-runs the compiled transpiler
    /// inside an isolated child process (<see cref="TranspilerDryRunWorker.ExecuteInChildProcess"/>).
    /// </summary>
    public static TranspilerDryRunResult DryRunTranspiler(
        SourceIndexHandle handle,
        string target,
        string modAssemblyPath,
        string transpilerTypeFullName,
        string transpilerMethodName,
        string? gameDir = null,
        int timeoutSeconds = 15,
        bool includeMods = false)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var transpilerFullName = $"{transpilerTypeFullName}.{transpilerMethodName}";
        if (string.IsNullOrWhiteSpace(target))
            return DryRunError(target, transpilerFullName, "Target method is required.");

        if (string.IsNullOrWhiteSpace(modAssemblyPath) || !File.Exists(modAssemblyPath))
            return DryRunError(target, transpilerFullName, $"Mod assembly not found: {modAssemblyPath}");

        if (string.IsNullOrWhiteSpace(transpilerTypeFullName) || string.IsNullOrWhiteSpace(transpilerMethodName))
            return DryRunError(target, transpilerFullName, "Transpiler type and method name are required.");

        var redirects = !string.IsNullOrWhiteSpace(gameDir)
            ? AssemblyRedirects.LoadFromGameDir(gameDir)
            : null;

        var view = CompactIlReader.Read(
            handle,
            new IlViewRequest(Target: target, Limit: 1, IncludeMods: includeMods),
            redirects);

        if (!view.Ok || string.IsNullOrWhiteSpace(view.MemberId))
        {
            return DryRunError(
                view.Signature ?? target,
                transpilerFullName,
                view.Error ?? $"Could not resolve target method '{target}'.");
        }

        var resolved = ResolveMemberLocation(handle, view.MemberId, includeMods);
        if (resolved is null)
        {
            return DryRunError(
                view.Signature ?? target,
                transpilerFullName,
                $"Could not locate assembly path and metadata token for '{view.MemberId}'.");
        }

        var request = new TranspilerDryRunRequest(
            TargetAssemblyPath: resolved.Value.AssemblyPath,
            TargetMetadataToken: resolved.Value.MetadataToken,
            ModAssemblyPath: modAssemblyPath,
            TranspilerTypeFullName: transpilerTypeFullName,
            TranspilerMethodName: transpilerMethodName,
            GameDir: gameDir,
            AdditionalSearchDirs: resolved.Value.SearchDirs,
            TimeoutSeconds: timeoutSeconds);

        return TranspilerDryRunWorker.ExecuteInChildProcess(request);
    }

    /// <summary>
    /// Formats a <see cref="TranspilerDryRunResult"/> into a concise pass/fail summary.
    /// </summary>
    public static string FormatDryRunResult(TranspilerDryRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        sb.Append("Status: ").AppendLine(result.Ok ? "PASS" : "FAIL");
        sb.Append("Target: ").AppendLine(result.TargetSignature);
        sb.Append("Transpiler: ").AppendLine(result.TranspilerFullName);
        sb.Append("Instructions: ")
            .Append(result.OriginalInstructionCount)
            .Append(" -> ")
            .Append(result.ResultInstructionCount)
            .Append(" (changed: ")
            .Append(result.ChangedInstructionCount);
        if (result.FirstChangedIndex is { } idx)
            sb.Append(", first at #").Append(idx);
        sb.AppendLine(")");

        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            if (!string.IsNullOrWhiteSpace(result.ExceptionType))
                sb.Append("Exception: ").AppendLine(result.ExceptionType);
            sb.Append("Error: ").AppendLine(result.Error);
        }

        if (result.ValidationErrors.Count > 0)
        {
            sb.AppendLine("Validation errors:");
            foreach (var err in result.ValidationErrors)
                sb.Append("  - ").AppendLine(err);
        }

        if (result.DiffSummary.Count > 0)
        {
            sb.AppendLine("Diff:");
            foreach (var line in result.DiffSummary)
                sb.Append("  ").AppendLine(line);
        }

        return sb.ToString().TrimEnd();
    }

    private static string GenerateCodeMatcherSnippet(IlMatchWindow match, string targetLabel)
    {
        var matchedLines = match.Instructions
            .Where(i => i.Index >= match.StartInstructionIndex && i.Index <= match.EndInstructionIndex)
            .ToList();

        var matchExprs = new List<string>(matchedLines.Count);
        foreach (var line in matchedLines)
            matchExprs.Add(BuildCodeMatchExpression(line));

        var escapedTarget = EscapeCSharpString(targetLabel);
        var sb = new StringBuilder();
        sb.AppendLine("// Remember: every label created with generator.DefineLabel() must be placed on an instruction (Harmony 3.0 rejects unplaced labels).");
        sb.AppendLine("var matcher = new CodeMatcher(instructions, generator)");
        sb.AppendLine("    .MatchStartForward(");
        for (var i = 0; i < matchExprs.Count; i++)
        {
            var suffix = i < matchExprs.Count - 1 ? "," : string.Empty;
            sb.Append("        ").Append(matchExprs[i]).AppendLine(suffix);
        }

        sb.AppendLine("    )");
        sb.Append("    .ThrowIfInvalid(\"Expected IL pattern not found in ")
            .Append(escapedTarget)
            .Append("\");");
        return sb.ToString();
    }

    private static string BuildCodeMatchExpression(IlInstructionLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.PropertyName))
        {
            var (declType, propName) = SplitDeclaringTypeAndMember(line.PropertyName);
            var accessor = line.IsPropertySetter == true ? "SetsProperty" : "GetsProperty";
            return $"CodeMatch.{accessor}(AccessTools.Property(typeof({declType}), \"{EscapeCSharpString(propName)}\"))";
        }

        var op = line.OpCode;
        if (op is "call" or "callvirt")
        {
            if (TryParseMemberDocId(line.MemberDocId, 'M', out var declType, out var methodName))
            {
                if (methodName is ".ctor" or "#ctor")
                    return $"new CodeMatch(OpCodes.{ToEmittedOpCodeName(op)}, AccessTools.Constructor(typeof({declType})))";

                return $"CodeMatch.Calls(AccessTools.Method(typeof({declType}), \"{EscapeCSharpString(methodName)}\"))";
            }

            return $"new CodeMatch(OpCodes.{ToEmittedOpCodeName(op)})";
        }

        if (op == "newobj")
        {
            if (TryParseMemberDocId(line.MemberDocId, 'M', out var declType, out _))
                return $"new CodeMatch(OpCodes.Newobj, AccessTools.Constructor(typeof({declType})))";

            return "new CodeMatch(OpCodes.Newobj)";
        }

        if (op is "ldfld" or "ldsfld")
        {
            if (TryParseMemberDocId(line.MemberDocId, 'F', out var declType, out var fieldName))
                return $"CodeMatch.LoadsField(AccessTools.Field(typeof({declType}), \"{EscapeCSharpString(fieldName)}\"))";

            return $"new CodeMatch(OpCodes.{ToEmittedOpCodeName(op)})";
        }

        if (op is "ldflda" or "ldsflda")
        {
            if (TryParseMemberDocId(line.MemberDocId, 'F', out var declType, out var fieldName))
                return $"CodeMatch.LoadsField(AccessTools.Field(typeof({declType}), \"{EscapeCSharpString(fieldName)}\"), useAddress: true)";

            return $"new CodeMatch(OpCodes.{ToEmittedOpCodeName(op)})";
        }

        if (op is "stfld" or "stsfld")
        {
            if (TryParseMemberDocId(line.MemberDocId, 'F', out var declType, out var fieldName))
                return $"CodeMatch.StoresField(AccessTools.Field(typeof({declType}), \"{EscapeCSharpString(fieldName)}\"))";

            return $"new CodeMatch(OpCodes.{ToEmittedOpCodeName(op)})";
        }

        if (op.StartsWith("ldloca", StringComparison.Ordinal))
            return "CodeMatch.LoadsLocal(useAddress: true)";

        if (op.StartsWith("ldloc", StringComparison.Ordinal))
            return "CodeMatch.LoadsLocal()";

        if (op.StartsWith("stloc", StringComparison.Ordinal))
            return "CodeMatch.StoresLocal()";

        if (op.StartsWith("ldarga", StringComparison.Ordinal))
            return "CodeMatch.LoadsArgument(useAddress: true)";

        if (op.StartsWith("ldarg", StringComparison.Ordinal))
            return "CodeMatch.LoadsArgument()";

        if (op == "ldstr" && !string.IsNullOrWhiteSpace(line.Operand))
            return $"new CodeMatch(OpCodes.Ldstr, {line.Operand})";

        if (op == "ldc.i4.m1")
            return "CodeMatch.LoadsConstant(-1)";

        if (op.StartsWith("ldc.i4.", StringComparison.Ordinal) &&
            op.Length == 8 &&
            char.IsAsciiDigit(op[7]))
        {
            return $"CodeMatch.LoadsConstant({op[7]})";
        }

        if (op is "ldc.i4" or "ldc.i4.s" &&
            long.TryParse(line.Operand, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intConst))
        {
            return $"CodeMatch.LoadsConstant({intConst.ToString(CultureInfo.InvariantCulture)})";
        }

        if (BranchOpCodes.Contains(op))
            return "CodeMatch.Branches()";

        return $"new CodeMatch(OpCodes.{ToEmittedOpCodeName(op)})";
    }

    private static (string DeclaringType, string MemberName) SplitDeclaringTypeAndMember(string fullMemberName)
    {
        var lastDot = fullMemberName.LastIndexOf('.');
        if (lastDot <= 0)
            return ("object", fullMemberName);

        var declType = fullMemberName[..lastDot].Replace('+', '.');
        var memberName = fullMemberName[(lastDot + 1)..];
        return (declType, memberName);
    }

    private static bool TryParseMemberDocId(
        string? docId,
        char expectedPrefix,
        out string declaringType,
        out string memberName)
    {
        declaringType = string.Empty;
        memberName = string.Empty;

        if (string.IsNullOrWhiteSpace(docId) || docId.Length < 3 || docId[0] != expectedPrefix || docId[1] != ':')
            return false;

        var body = docId[2..];
        var parenIdx = body.IndexOf('(');
        if (parenIdx >= 0)
            body = body[..parenIdx];

        var lastDot = body.LastIndexOf('.');
        if (lastDot <= 0)
            return false;

        var rawType = body[..lastDot];
        var rawMember = body[(lastDot + 1)..];

        var tickIdx = rawMember.IndexOf("``", StringComparison.Ordinal);
        if (tickIdx >= 0)
            rawMember = rawMember[..tickIdx];

        declaringType = rawType.Replace('+', '.');
        memberName = rawMember;
        return true;
    }

    private static string ToEmittedOpCodeName(string ilOpCode)
    {
        var parts = ilOpCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder(ilOpCode.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
                sb.Append('_');

            var part = parts[i];
            if (part.Length == 0)
                continue;

            sb.Append(char.ToUpperInvariant(part[0]));
            if (part.Length > 1)
                sb.Append(part[1..]);
        }

        return sb.ToString();
    }

    private static string EscapeCSharpString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

    private static (string AssemblyPath, int MetadataToken, IReadOnlyList<string> SearchDirs)? ResolveMemberLocation(
        SourceIndexHandle handle,
        string memberId,
        bool includeMods)
    {
        var connections = new List<SqliteConnection>();
        try
        {
            connections.Add(SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true));
            if (includeMods &&
                !string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) &&
                File.Exists(handle.ModsSymbolsDbPath))
            {
                connections.Add(SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true));
            }

            string? assemblyPath = null;
            int? metadataToken = null;

            foreach (var conn in connections)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT a.path, m.metadata_token
                    FROM members m
                    JOIN assemblies a ON a.name = m.assembly
                    WHERE m.id = @id
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("@id", memberId);

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    assemblyPath = reader.GetString(0);
                    metadataToken = reader.GetInt32(1);
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(assemblyPath) || metadataToken is null)
                return null;

            var dirs = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var conn in connections)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT DISTINCT path FROM assemblies;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var dir = Path.GetDirectoryName(reader.GetString(0));
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    {
                        var full = Path.GetFullPath(dir);
                        if (seen.Add(full))
                            dirs.Add(full);
                    }
                }
            }

            return (assemblyPath, metadataToken.Value, dirs);
        }
        finally
        {
            foreach (var conn in connections)
                conn.Dispose();
        }
    }

    private static TranspilerDryRunResult DryRunError(
        string targetSignature,
        string transpilerFullName,
        string error) =>
        new(
            Ok: false,
            TargetSignature: targetSignature,
            TranspilerFullName: transpilerFullName,
            OriginalInstructionCount: 0,
            ResultInstructionCount: 0,
            ChangedInstructionCount: 0,
            FirstChangedIndex: null,
            DiffSummary: [],
            ValidationErrors: [],
            ExceptionType: null,
            Error: error);
}
