using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

/// <summary>
/// Renders any indexed method's IL body in compact, agent-readable form with resolved member names,
/// typed locals, branch labels, C# sequence-point mapping, range slicing, and pattern search.
/// </summary>
public static class CompactIlReader
{
    public const int DefaultLimit = 80;
    public const int MaxLimit = 300;
    public const int DefaultContext = 5;
    public const int MaxContext = 30;

    private const int DefaultGapMax = 8;
    private const int MaxStringLiteralLength = 80;
    private const int MaxSourceLineLength = 120;

    private sealed record ResolvedMethodRow(
        string MemberId,
        string TypeId,
        string AssemblyName,
        string AssemblyPath,
        string DeclaringFullName,
        string Signature,
        int MetadataToken,
        string? SourceFile,
        int? StartLine,
        int? EndLine,
        bool IsMod);

    private sealed record SequencePointEntry(int IlOffset, int IlEndOffset, int StartLine);

    private abstract record PatternStep;
    private sealed record SingleWildcardStep : PatternStep;
    private sealed record GapWildcardStep(int MaxGap) : PatternStep;
    private sealed record InstructionMatchStep(string[] Terms) : PatternStep;

    private static readonly HashSet<string> PrefixOpCodes = new(StringComparer.Ordinal)
    {
        "tail",
        "unaligned",
        "volatile",
        "constrained",
        "readonly"
    };

    private static readonly HashSet<string> OpcodeFamilyTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "ldarg", "starg", "ldarga",
        "ldloc", "stloc", "ldloca",
        "ldc.i4", "ldc.i8", "ldc.r4", "ldc.r8",
        "br", "brfalse", "brtrue", "beq", "bne.un", "bge", "bgt", "ble", "blt",
        "bge.un", "bgt.un", "ble.un", "blt.un", "leave",
        "ldind", "stind", "ldelem", "stelem", "ldelema",
        "conv", "newarr", "box", "unbox", "call*"
    };

    private static readonly HashSet<string> KnownOpCodes = BuildKnownOpCodes();

    private static HashSet<string> BuildKnownOpCodes()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var opCode in Enum.GetValues<ILOpCode>())
            set.Add(FormatOpCode(opCode));
        return set;
    }

    /// <summary>
    /// Resolves <see cref="IlViewRequest.Target"/> in the symbol index, decodes its IL body,
    /// maps sequence points to C# source lines, and applies search or range slicing.
    /// </summary>
    public static IlViewResult Read(
        SourceIndexHandle handle,
        IlViewRequest request,
        AssemblyRedirects? redirects = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Target))
            return ErrorResult(handle.BuildKey, request.Target, "Target method is required.");

        var limit = request.Limit <= 0 ? DefaultLimit : Math.Min(request.Limit, MaxLimit);
        var context = Math.Clamp(request.Context, 0, MaxContext);

        var connections = new List<(SqliteConnection Conn, bool IsMod)>();
        try
        {
            connections.Add((SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true), false));
            if (request.IncludeMods &&
                !string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) &&
                File.Exists(handle.ModsSymbolsDbPath))
            {
                connections.Add((SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true), true));
            }

            var (resolved, ambiguous, error) = ResolveMethod(connections, request.Target.Trim());
            if (error is not null)
                return ErrorResult(handle.BuildKey, request.Target, error, ambiguous);

            var targetRow = resolved!;
            if (!File.Exists(targetRow.AssemblyPath))
            {
                return ErrorResult(
                    handle.BuildKey,
                    request.Target,
                    $"Assembly file not found on disk: {targetRow.AssemblyPath}");
            }

            var searchDirs = CollectAssemblySearchDirs(connections, targetRow.AssemblyPath);

            using var peFile = new PEFile(targetRow.AssemblyPath);
            using var resolver = new IndexAssemblyResolver(targetRow.AssemblyPath, redirects, searchDirs);
            var typeSystem = new DecompilerTypeSystem(peFile, resolver);
            var mainModule = typeSystem.MainModule;

            var entityHandle = MetadataTokens.EntityHandle(targetRow.MetadataToken);
            if (entityHandle.Kind != HandleKind.MethodDefinition)
            {
                return ErrorResult(
                    handle.BuildKey,
                    request.Target,
                    $"Resolved member '{targetRow.MemberId}' is not a method definition.");
            }

            var methodHandle = (MethodDefinitionHandle)entityHandle;
            var resolvedMethod = (IMethod)mainModule.ResolveEntity(methodHandle);

            var isStateMachineBody = false;
            string? stateMachineNote = null;
            var displaySignature = $"{targetRow.DeclaringFullName}.{targetRow.Signature}";

            var stateMachineType = FindStateMachineType(resolvedMethod);
            if (stateMachineType is not null)
            {
                var moveNext = stateMachineType.GetDefinition()?.Methods
                    .FirstOrDefault(m => m.Name == "MoveNext" && m.Parameters.Count == 0);

                if (request.FollowStateMachine && moveNext is not null && !moveNext.MetadataToken.IsNil)
                {
                    methodHandle = (MethodDefinitionHandle)moveNext.MetadataToken;
                    resolvedMethod = moveNext;
                    isStateMachineBody = true;
                    stateMachineNote = $"Showing state machine {stateMachineType.FullName}.MoveNext() IL.";
                    displaySignature = $"{stateMachineType.FullName}.MoveNext()";
                }
                else if (!request.FollowStateMachine && IsTinyStateMachineWrapper(peFile, methodHandle))
                {
                    stateMachineNote =
                        $"Iterator/async wrapper; pass follow_state_machine=true or target {stateMachineType.FullName}.MoveNext to inspect MoveNext() IL.";
                }
            }

            if (!IlBodyHasher.TryDecodeBody(peFile, methodHandle, out var body, out var decoded, out _) || body is null)
            {
                return new IlViewResult(
                    Ok: false,
                    BuildKey: handle.BuildKey,
                    Target: request.Target,
                    MemberId: targetRow.MemberId,
                    Signature: displaySignature,
                    AssemblyName: targetRow.AssemblyName,
                    SourceFile: targetRow.SourceFile,
                    StartLine: targetRow.StartLine,
                    EndLine: targetRow.EndLine,
                    IsStateMachineBody: isStateMachineBody,
                    StateMachineNote: stateMachineNote,
                    Locals: [],
                    TotalInstructions: 0,
                    LeftOut: 0,
                    Instructions: [],
                    Matches: null,
                    Hint: null,
                    Error: "Method has no IL body (abstract, extern, or internal call).");
            }

            var genericContext = new GenericContext(resolvedMethod.DeclaringType?.TypeParameters, resolvedMethod.TypeParameters);
            var locals = DecodeLocals(mainModule, body, genericContext);

            var activeDb = connections.First(c => c.IsMod == targetRow.IsMod).Conn;
            var sequencePoints = LoadSequencePoints(activeDb, targetRow.MemberId);
            var sourceFile = targetRow.SourceFile;
            var startLine = targetRow.StartLine;
            var endLine = targetRow.EndLine;

            if (sequencePoints.Count == 0 && !targetRow.IsMod && handle.EnsureTypeDecompiled is not null)
            {
                var topLevelTypeId = FindTopLevelTypeId(activeDb, targetRow.TypeId);
                // Never hold an open transaction across EnsureTypeDecompiled so WAL writes are visible immediately.
                handle.EnsureTypeDecompiled(topLevelTypeId);
                sequencePoints = LoadSequencePoints(activeDb, targetRow.MemberId);
                (sourceFile, startLine, endLine) = RefreshMemberLocation(activeDb, targetRow.MemberId, sourceFile, startLine, endLine);
            }

            var sourceLines = LoadSourceLines(handle.SourceDir, sourceFile);
            var allInstructions = BuildInstructionLines(
                peFile,
                mainModule,
                resolvedMethod,
                genericContext,
                decoded,
                sequencePoints,
                sourceLines);

            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                var allMatches = SearchInstructions(allInstructions, request.Search, context);
                var cappedMatches = new List<IlMatchWindow>(allMatches.Count);
                var includedCount = 0;

                foreach (var match in allMatches)
                {
                    if (cappedMatches.Count > 0 && includedCount + match.Instructions.Count > limit)
                        break;

                    cappedMatches.Add(match);
                    includedCount += match.Instructions.Count;
                }

                var omittedMatches = allMatches.Count - cappedMatches.Count;
                var hint = omittedMatches > 0
                    ? $"{omittedMatches} more match window(s) omitted; increase limit (max {MaxLimit}) or refine search."
                    : null;

                return new IlViewResult(
                    Ok: true,
                    BuildKey: handle.BuildKey,
                    Target: request.Target,
                    MemberId: targetRow.MemberId,
                    Signature: displaySignature,
                    AssemblyName: targetRow.AssemblyName,
                    SourceFile: sourceFile,
                    StartLine: startLine,
                    EndLine: endLine,
                    IsStateMachineBody: isStateMachineBody,
                    StateMachineNote: stateMachineNote,
                    Locals: locals,
                    TotalInstructions: allInstructions.Count,
                    LeftOut: omittedMatches > 0 ? Math.Max(0, allInstructions.Count - includedCount) : 0,
                    Instructions: [],
                    Matches: cappedMatches,
                    Hint: hint,
                    Error: null);
            }

            var sliced = SliceInstructions(allInstructions, request, context, limit);
            var leftOut = Math.Max(0, allInstructions.Count - sliced.Count);
            var sliceHint = leftOut > 0
                ? "Narrow with search=\"<opcode/member>\", csharp_line=<line>, or start_offset/end_offset."
                : null;

            return new IlViewResult(
                Ok: true,
                BuildKey: handle.BuildKey,
                Target: request.Target,
                MemberId: targetRow.MemberId,
                Signature: displaySignature,
                AssemblyName: targetRow.AssemblyName,
                SourceFile: sourceFile,
                StartLine: startLine,
                EndLine: endLine,
                IsStateMachineBody: isStateMachineBody,
                StateMachineNote: stateMachineNote,
                Locals: locals,
                TotalInstructions: allInstructions.Count,
                LeftOut: leftOut,
                Instructions: sliced,
                Matches: null,
                Hint: sliceHint,
                Error: null);
        }
        finally
        {
            foreach (var (conn, _) in connections)
                conn.Dispose();
        }
    }

    /// <summary>
    /// Parses a multi-step pattern (separated by <c>;</c> or newlines, supporting <c>*</c> and <c>...</c> wildcards)
    /// and returns all non-overlapping match windows across <paramref name="allInstructions"/>.
    /// </summary>
    public static IReadOnlyList<IlMatchWindow> SearchInstructions(
        IReadOnlyList<IlInstructionLine> allInstructions,
        string pattern,
        int context = DefaultContext)
    {
        ArgumentNullException.ThrowIfNull(allInstructions);
        if (string.IsNullOrWhiteSpace(pattern) || allInstructions.Count == 0)
            return [];

        var clampedContext = Math.Clamp(context, 0, MaxContext);
        var steps = ParsePattern(pattern);
        if (steps.Count == 0)
            return [];

        var matches = new List<IlMatchWindow>();
        var idx = 0;

        while (idx < allInstructions.Count)
        {
            if (TryMatchAt(allInstructions, idx, steps, 0, out var matchEndIdx))
            {
                var winStart = Math.Max(0, idx - clampedContext);
                var winEnd = Math.Min(allInstructions.Count - 1, matchEndIdx + clampedContext);
                var slice = new List<IlInstructionLine>(winEnd - winStart + 1);
                for (var k = winStart; k <= winEnd; k++)
                    slice.Add(allInstructions[k]);

                int? csharpLine = null;
                for (var k = idx; k <= matchEndIdx; k++)
                {
                    if (allInstructions[k].CSharpLine is { } ln)
                    {
                        csharpLine = ln;
                        break;
                    }
                }

                matches.Add(new IlMatchWindow(
                    MatchIndex: matches.Count + 1,
                    StartInstructionIndex: idx,
                    EndInstructionIndex: matchEndIdx,
                    StartOffset: allInstructions[idx].ByteOffset,
                    EndOffset: allInstructions[matchEndIdx].ByteOffset,
                    CSharpLine: csharpLine,
                    Instructions: slice));

                idx = matchEndIdx + 1;
            }
            else
            {
                idx++;
            }
        }

        return matches;
    }

    /// <summary>
    /// Formats an <see cref="IlViewResult"/> as a compact, token-efficient text block.
    /// </summary>
    public static string FormatText(IlViewResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();

        if (!result.Ok)
        {
            sb.Append("Error: ").AppendLine(result.Error ?? "Unknown error.");
            if (result.AmbiguousMatches is { Count: > 0 })
            {
                sb.AppendLine("Matches:");
                foreach (var m in result.AmbiguousMatches)
                    sb.Append("  - ").AppendLine(m);
            }
            return sb.ToString().TrimEnd();
        }

        sb.Append("Method: ")
            .Append(result.Signature)
            .Append(" [")
            .Append(result.AssemblyName)
            .Append("] (")
            .Append(result.TotalInstructions)
            .AppendLine(" instructions)");

        if (!string.IsNullOrWhiteSpace(result.SourceFile))
        {
            sb.Append("Source: ").Append(result.SourceFile);
            if (result.StartLine is { } sLine)
            {
                sb.Append(':').Append(sLine);
                if (result.EndLine is { } eLine && eLine != sLine)
                    sb.Append('-').Append(eLine);
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(result.StateMachineNote))
            sb.Append("Note: ").AppendLine(result.StateMachineNote);

        if (result.Locals.Count > 0)
        {
            sb.Append("Locals: ");
            sb.AppendLine(string.Join(", ", result.Locals.Select(l => $"V_{l.Index} ({l.TypeName})")));
        }

        var fileName = !string.IsNullOrWhiteSpace(result.SourceFile)
            ? Path.GetFileName(result.SourceFile)
            : null;

        if (result.Matches is not null)
        {
            if (result.Matches.Count == 0)
            {
                sb.AppendLine("No matches found.");
            }
            else
            {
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

                    AppendInstructionBlock(
                        sb,
                        match.Instructions,
                        fileName,
                        highlightStart: match.StartInstructionIndex,
                        highlightEnd: match.EndInstructionIndex);
                }
            }
        }
        else
        {
            AppendInstructionBlock(sb, result.Instructions, fileName, highlightStart: null, highlightEnd: null);
        }

        if (result.LeftOut > 0)
        {
            sb.Append("... ").Append(result.LeftOut).Append(" more instructions omitted.");
            if (!string.IsNullOrWhiteSpace(result.Hint))
                sb.Append(' ').Append(result.Hint);
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendInstructionBlock(
        StringBuilder sb,
        IReadOnlyList<IlInstructionLine> instructions,
        string? fileName,
        int? highlightStart,
        int? highlightEnd)
    {
        int? lastLine = null;
        foreach (var instr in instructions)
        {
            if (instr.CSharpLine is { } csLine && csLine != lastLine)
            {
                lastLine = csLine;
                sb.Append("// ");
                if (!string.IsNullOrEmpty(fileName))
                    sb.Append(fileName).Append(':');
                sb.Append(csLine);
                if (!string.IsNullOrWhiteSpace(instr.CSharpSourceText))
                    sb.Append(": ").Append(instr.CSharpSourceText);
                sb.AppendLine();
            }

            if (highlightStart is { } hs && highlightEnd is { } he)
            {
                var marker = instr.Index >= hs && instr.Index <= he ? ">> " : "   ";
                sb.Append(marker);
            }

            sb.AppendLine(instr.Formatted);
        }
    }

    private static IlViewResult ErrorResult(
        string buildKey,
        string target,
        string error,
        IReadOnlyList<string>? ambiguousMatches = null) =>
        new(
            Ok: false,
            BuildKey: buildKey,
            Target: target,
            MemberId: null,
            Signature: null,
            AssemblyName: null,
            SourceFile: null,
            StartLine: null,
            EndLine: null,
            IsStateMachineBody: false,
            StateMachineNote: null,
            Locals: [],
            TotalInstructions: 0,
            LeftOut: 0,
            Instructions: [],
            Matches: null,
            Hint: null,
            Error: error,
            AmbiguousMatches: ambiguousMatches);

    private static (ResolvedMethodRow? Method, IReadOnlyList<string>? Ambiguous, string? Error) ResolveMethod(
        List<(SqliteConnection Conn, bool IsMod)> connections,
        string target)
    {
        var matches = new List<ResolvedMethodRow>();

        if (target.StartsWith("M:", StringComparison.Ordinal))
        {
            foreach (var (conn, isMod) in connections)
            {
                matches.AddRange(QueryMembers(
                    conn,
                    isMod,
                    "m.id = @id AND m.kind IN ('method', 'constructor')",
                    ("@id", target)));
            }

            return SelectSingleOrError(matches, target);
        }

        // Normalize :: separator when not a DocID
        var normalized = target.Replace("::", ".", StringComparison.Ordinal);
        var parenIdx = normalized.IndexOf('(');
        var prefix = parenIdx >= 0 ? normalized[..parenIdx] : normalized;
        var paramFilter = parenIdx >= 0 ? NormalizeParamList(normalized[parenIdx..]) : null;

        if (!TrySplitTypeAndMember(prefix, out var typePart, out var memberPart))
            return (null, null, $"Invalid method target '{target}'. Expected Type.Method or M:... DocID.");

        var hasNamespace = typePart.Contains('.', StringComparison.Ordinal) || typePart.Contains('+', StringComparison.Ordinal);

        foreach (var (conn, isMod) in connections)
        {
            var typeClause = hasNamespace
                ? "t.full_name = @typeName COLLATE NOCASE"
                : "t.name = @typeName COLLATE NOCASE";

            var candidates = QueryMembers(
                conn,
                isMod,
                $"{typeClause} AND m.name = @memberName COLLATE NOCASE AND m.kind IN ('method', 'constructor')",
                ("@typeName", typePart),
                ("@memberName", memberPart));

            if (paramFilter is not null)
            {
                candidates = candidates
                    .Where(c => SignatureMatchesParams(c.Signature, paramFilter))
                    .ToList();
            }

            matches.AddRange(candidates);
        }

        if (matches.Count > 0)
            return SelectSingleOrError(matches, target);

        // Property name shortcut when no parameter list was provided
        if (paramFilter is null)
        {
            var propResult = ResolvePropertyShortcut(connections, typePart, memberPart, hasNamespace, target);
            if (propResult.Method is not null || propResult.Ambiguous is not null)
                return propResult;
        }

        return (null, null, $"Method '{target}' not found in symbol index.");
    }

    private static (ResolvedMethodRow? Method, IReadOnlyList<string>? Ambiguous, string? Error) ResolvePropertyShortcut(
        List<(SqliteConnection Conn, bool IsMod)> connections,
        string typePart,
        string propName,
        bool hasNamespace,
        string originalTarget)
    {
        var typeClause = hasNamespace
            ? "t.full_name = @typeName COLLATE NOCASE"
            : "t.name = @typeName COLLATE NOCASE";

        var accessorMatches = new List<ResolvedMethodRow>();

        foreach (var (conn, isMod) in connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT m.type_id
                FROM members m
                JOIN types t ON t.id = m.type_id
                WHERE {typeClause} AND m.name = @propName COLLATE NOCASE AND m.kind = 'property';
                """;
            cmd.Parameters.AddWithValue("@typeName", typePart);
            cmd.Parameters.AddWithValue("@propName", propName);

            var typeIds = new List<string>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                    typeIds.Add(reader.GetString(0));
            }

            foreach (var typeId in typeIds)
            {
                var accessors = QueryMembers(
                    conn,
                    isMod,
                    "m.type_id = @typeId AND m.kind = 'method' AND (m.name = @getter COLLATE NOCASE OR m.name = @setter COLLATE NOCASE)",
                    ("@typeId", typeId),
                    ("@getter", "get_" + propName),
                    ("@setter", "set_" + propName));
                accessorMatches.AddRange(accessors);
            }
        }

        if (accessorMatches.Count == 0)
            return (null, null, null);

        if (accessorMatches.Count == 1)
            return (accessorMatches[0], null, null);

        var formatted = accessorMatches
            .Select(m => $"{m.MemberId} ({m.DeclaringFullName}.{m.Signature})")
            .ToArray();
        return (
            null,
            formatted,
            $"Property '{originalTarget}' has multiple accessors; specify 'get_{propName}' or 'set_{propName}'.");
    }

    private static (ResolvedMethodRow? Method, IReadOnlyList<string>? Ambiguous, string? Error) SelectSingleOrError(
        List<ResolvedMethodRow> matches,
        string target)
    {
        if (matches.Count == 0)
            return (null, null, $"Method '{target}' not found in symbol index.");

        if (matches.Count == 1)
            return (matches[0], null, null);

        var formatted = matches
            .Select(m => $"{m.MemberId} ({m.DeclaringFullName}.{m.Signature})")
            .ToArray();
        return (
            null,
            formatted,
            $"Ambiguous method target '{target}' matched {matches.Count} overloads. Specify an exact M:... DocID or parameter list.");
    }

    private static List<ResolvedMethodRow> QueryMembers(
        SqliteConnection conn,
        bool isMod,
        string whereClause,
        params (string Name, object Value)[] parameters)
    {
        var list = new List<ResolvedMethodRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT m.id, m.type_id, m.assembly, a.path, t.full_name, m.signature, m.metadata_token,
                   m.source_file, m.start_line, m.end_line
            FROM members m
            JOIN types t ON t.id = m.type_id
            JOIN assemblies a ON a.name = m.assembly
            WHERE {whereClause}
            ORDER BY m.id;
            """;

        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ResolvedMethodRow(
                MemberId: reader.GetString(0),
                TypeId: reader.GetString(1),
                AssemblyName: reader.GetString(2),
                AssemblyPath: reader.GetString(3),
                DeclaringFullName: reader.GetString(4),
                Signature: reader.GetString(5),
                MetadataToken: reader.GetInt32(6),
                SourceFile: reader.IsDBNull(7) ? null : reader.GetString(7),
                StartLine: reader.IsDBNull(8) ? null : reader.GetInt32(8),
                EndLine: reader.IsDBNull(9) ? null : reader.GetInt32(9),
                IsMod: isMod));
        }

        return list;
    }

    private static bool TrySplitTypeAndMember(string prefix, out string typePart, out string memberPart)
    {
        if (prefix.EndsWith("..ctor", StringComparison.Ordinal))
        {
            typePart = prefix[..^6];
            memberPart = ".ctor";
            return !string.IsNullOrWhiteSpace(typePart);
        }

        if (prefix.EndsWith("..cctor", StringComparison.Ordinal))
        {
            typePart = prefix[..^7];
            memberPart = ".cctor";
            return !string.IsNullOrWhiteSpace(typePart);
        }

        var lastDot = prefix.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= prefix.Length - 1)
        {
            typePart = string.Empty;
            memberPart = string.Empty;
            return false;
        }

        typePart = prefix[..lastDot];
        memberPart = prefix[(lastDot + 1)..];
        return true;
    }

    private static string NormalizeParamList(string paramSection)
    {
        var inner = paramSection.Trim();
        if (inner.StartsWith('(') && inner.EndsWith(')'))
            inner = inner[1..^1];
        if (string.IsNullOrWhiteSpace(inner))
            return "()";

        var parts = inner.Split(',').Select(p => NormalizeTypeAlias(p.Trim()));
        return $"({string.Join(", ", parts)})";
    }

    private static string NormalizeTypeAlias(string typeName) =>
        typeName switch
        {
            "bool" => "Boolean",
            "byte" => "Byte",
            "sbyte" => "SByte",
            "char" => "Char",
            "short" => "Int16",
            "ushort" => "UInt16",
            "int" => "Int32",
            "uint" => "UInt32",
            "long" => "Int64",
            "ulong" => "UInt64",
            "float" => "Single",
            "double" => "Double",
            "decimal" => "Decimal",
            "string" => "String",
            "object" => "Object",
            _ => typeName
        };

    private static bool SignatureMatchesParams(string signature, string normalizedParams)
    {
        var idx = signature.IndexOf('(');
        if (idx < 0)
            return false;
        return string.Equals(
            NormalizeParamList(signature[idx..]),
            normalizedParams,
            StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> CollectAssemblySearchDirs(
        List<(SqliteConnection Conn, bool IsMod)> connections,
        string primaryAssemblyPath)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;
            var full = Path.GetFullPath(dir);
            if (seen.Add(full))
                dirs.Add(full);
        }

        AddDir(Path.GetDirectoryName(primaryAssemblyPath));

        foreach (var (conn, _) in connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT path FROM assemblies;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                AddDir(Path.GetDirectoryName(reader.GetString(0)));
        }

        return dirs;
    }

    private static IType? FindStateMachineType(IMethod method)
    {
        foreach (var attr in method.GetAttributes())
        {
            var fullName = attr.AttributeType.FullName;
            if (fullName is "System.Runtime.CompilerServices.IteratorStateMachineAttribute"
                or "System.Runtime.CompilerServices.AsyncStateMachineAttribute")
            {
                if (attr.FixedArguments.Length > 0 && attr.FixedArguments[0].Value is IType smType)
                    return smType;
            }
        }

        return null;
    }

    private static bool IsTinyStateMachineWrapper(PEFile peFile, MethodDefinitionHandle methodHandle)
    {
        if (!IlBodyHasher.TryDecodeBody(peFile, methodHandle, out _, out var instructions, out _))
            return false;

        if (instructions.Count > 15)
            return false;

        var hasNewObj = instructions.Any(i => i.OpCode == ILOpCode.Newobj);
        var hasRet = instructions.Any(i => i.OpCode == ILOpCode.Ret);
        return hasNewObj && hasRet;
    }

    private static List<IlLocalInfo> DecodeLocals(
        MetadataModule module,
        MethodBodyBlock body,
        GenericContext genericContext)
    {
        if (body.LocalSignature.IsNil)
            return [];

        try
        {
            var types = module.DecodeLocalSignature(body.LocalSignature, genericContext);
            var locals = new List<IlLocalInfo>(types.Length);
            for (var i = 0; i < types.Length; i++)
            {
                var localType = types[i];
                var shortName = SymbolId.ShortTypeName(SymbolId.ForType(localType));
                locals.Add(new IlLocalInfo(i, shortName, localType.FullName));
            }
            return locals;
        }
        catch
        {
            return [];
        }
    }

    private static List<SequencePointEntry> LoadSequencePoints(SqliteConnection conn, string memberId)
    {
        var list = new List<SequencePointEntry>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT il_offset, il_end_offset, start_line
            FROM sequence_points
            WHERE member_id = @memberId
            ORDER BY il_offset;
            """;
        cmd.Parameters.AddWithValue("@memberId", memberId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new SequencePointEntry(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));

        return list;
    }

    private static string FindTopLevelTypeId(SqliteConnection conn, string startingTypeId)
    {
        var current = startingTypeId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (visited.Add(current))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT declaring_type_id FROM types WHERE id = @id LIMIT 1;";
            cmd.Parameters.AddWithValue("@id", current);
            var parent = cmd.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(parent))
                return current;
            current = parent;
        }
        return current;
    }

    private static (string? SourceFile, int? StartLine, int? EndLine) RefreshMemberLocation(
        SqliteConnection conn,
        string memberId,
        string? fallbackFile,
        int? fallbackStart,
        int? fallbackEnd)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT source_file, start_line, end_line FROM members WHERE id = @id LIMIT 1;";
        cmd.Parameters.AddWithValue("@id", memberId);
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            return (
                reader.IsDBNull(0) ? fallbackFile : reader.GetString(0),
                reader.IsDBNull(1) ? fallbackStart : reader.GetInt32(1),
                reader.IsDBNull(2) ? fallbackEnd : reader.GetInt32(2));
        }
        return (fallbackFile, fallbackStart, fallbackEnd);
    }

    private static string[]? LoadSourceLines(string sourceDir, string? sourceFile)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(sourceFile))
            return null;

        var fullPath = Path.Combine(sourceDir, sourceFile);
        return File.Exists(fullPath) ? File.ReadAllLines(fullPath) : null;
    }

    private static List<IlInstructionLine> BuildInstructionLines(
        PEFile peFile,
        MetadataModule mainModule,
        IMethod resolvedMethod,
        GenericContext genericContext,
        List<IlBodyHasher.DecodedInstruction> decoded,
        List<SequencePointEntry> sequencePoints,
        string[]? sourceLines)
    {
        var branchTargets = new HashSet<int>();
        foreach (var instr in decoded)
        {
            if (instr.OperandKind is IlBodyHasher.OperandKind.ShortInlineBrTarget or IlBodyHasher.OperandKind.InlineBrTarget)
            {
                branchTargets.Add(instr.NextByteOffset + (int)instr.IntOperand);
            }
            else if (instr.OperandKind == IlBodyHasher.OperandKind.InlineSwitch && instr.SwitchTargets is not null)
            {
                foreach (var delta in instr.SwitchTargets)
                    branchTargets.Add(instr.NextByteOffset + delta);
            }
        }

        var result = new List<IlInstructionLine>(decoded.Count);
        int? prevCSharpLine = null;

        for (var i = 0; i < decoded.Count; i++)
        {
            var instr = decoded[i];
            var offsetHex = $"IL_{instr.ByteOffset:X4}";
            var opCodeText = FormatOpCode(instr.OpCode);
            var label = branchTargets.Contains(instr.ByteOffset) ? $"L_{instr.ByteOffset:X4}" : null;

            var (operand, branchTargetLabel, memberDocId, propertyName, isPropertySetter) = FormatOperand(
                peFile,
                mainModule,
                resolvedMethod,
                genericContext,
                instr);

            var csharpLine = MapCSharpLine(sequencePoints, instr.ByteOffset);
            string? csharpSourceText = null;
            if (csharpLine is { } ln && ln != prevCSharpLine && sourceLines is not null && ln >= 1 && ln <= sourceLines.Length)
            {
                var trimmed = sourceLines[ln - 1].Trim();
                csharpSourceText = trimmed.Length > MaxSourceLineLength
                    ? trimmed[..(MaxSourceLineLength - 3)] + "..."
                    : trimmed;
            }
            prevCSharpLine = csharpLine;

            var bodyText = operand is not null ? $"{offsetHex}: {opCodeText} {operand}" : $"{offsetHex}: {opCodeText}";
            var formatted = label is not null ? $"{label}: {bodyText}" : $"  {bodyText}";

            result.Add(new IlInstructionLine(
                Index: i,
                ByteOffset: instr.ByteOffset,
                OffsetHex: offsetHex,
                OpCode: opCodeText,
                Operand: operand,
                Label: label,
                BranchTargetLabel: branchTargetLabel,
                MemberDocId: memberDocId,
                PropertyName: propertyName,
                IsPropertySetter: isPropertySetter,
                CSharpLine: csharpLine,
                CSharpSourceText: csharpSourceText,
                Formatted: formatted));
        }

        return result;
    }

    private static string FormatOpCode(ILOpCode opCode)
    {
        var raw = opCode.ToString().ToLowerInvariant().Replace('_', '.');
        return PrefixOpCodes.Contains(raw) ? raw + "." : raw;
    }

    private static (string? Operand, string? BranchTargetLabel, string? MemberDocId, string? PropertyName, bool? IsPropertySetter) FormatOperand(
        PEFile peFile,
        MetadataModule mainModule,
        IMethod resolvedMethod,
        GenericContext genericContext,
        IlBodyHasher.DecodedInstruction instr)
    {
        switch (instr.OperandKind)
        {
            case IlBodyHasher.OperandKind.InlineNone:
                return (FormatImplicitVarOperand(resolvedMethod, instr.OpCode), null, null, null, null);

            case IlBodyHasher.OperandKind.ShortInlineI:
            case IlBodyHasher.OperandKind.InlineI:
            case IlBodyHasher.OperandKind.InlineI8:
                return (instr.IntOperand.ToString(CultureInfo.InvariantCulture), null, null, null, null);

            case IlBodyHasher.OperandKind.ShortInlineR:
            case IlBodyHasher.OperandKind.InlineR:
                return (instr.FloatOperand.ToString(CultureInfo.InvariantCulture), null, null, null, null);

            case IlBodyHasher.OperandKind.ShortInlineVar:
            case IlBodyHasher.OperandKind.InlineVar:
                {
                    var varIdx = (int)instr.IntOperand;
                    var op = IsArgumentOpCode(instr.OpCode)
                        ? FormatArgName(resolvedMethod, varIdx)
                        : $"V_{varIdx}";
                    return (op, null, null, null, null);
                }

            case IlBodyHasher.OperandKind.ShortInlineBrTarget:
            case IlBodyHasher.OperandKind.InlineBrTarget:
                {
                    var targetOffset = instr.NextByteOffset + (int)instr.IntOperand;
                    var targetLabel = $"L_{targetOffset:X4}";
                    return (targetLabel, targetLabel, null, null, null);
                }

            case IlBodyHasher.OperandKind.InlineSwitch:
                {
                    var targets = instr.SwitchTargets!
                        .Select(d => $"L_{instr.NextByteOffset + d:X4}");
                    return ($"({string.Join(", ", targets)})", null, null, null, null);
                }

            case IlBodyHasher.OperandKind.InlineString:
                {
                    var handle = MetadataTokens.UserStringHandle(instr.TokenOperand);
                    var raw = peFile.Metadata.GetUserString(handle);
                    return (EscapeAndTruncateString(raw), null, null, null, null);
                }

            case IlBodyHasher.OperandKind.InlineType:
                {
                    try
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        var type = mainModule.ResolveType(handle, genericContext);
                        return (SymbolId.ShortTypeName(SymbolId.ForType(type)), null, SymbolId.ForType(type), null, null);
                    }
                    catch
                    {
                        return ($"0x{instr.TokenOperand:X8}", null, null, null, null);
                    }
                }

            case IlBodyHasher.OperandKind.InlineMethod:
            case IlBodyHasher.OperandKind.InlineField:
            case IlBodyHasher.OperandKind.InlineTok:
                {
                    try
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        var entity = mainModule.ResolveEntity(handle, genericContext);
                        return entity switch
                        {
                            IMethod m => FormatMethodOperand(m),
                            IField f => FormatFieldOperand(f),
                            IType t => (SymbolId.ShortTypeName(SymbolId.ForType(t)), null, SymbolId.ForType(t), null, null),
                            _ => ($"0x{instr.TokenOperand:X8}", null, null, null, null)
                        };
                    }
                    catch
                    {
                        return ($"0x{instr.TokenOperand:X8}", null, null, null, null);
                    }
                }

            case IlBodyHasher.OperandKind.InlineSig:
                return ($"sig_0x{instr.TokenOperand:X8}", null, null, null, null);

            default:
                return (null, null, null, null, null);
        }
    }

    private static (string? Operand, string? BranchTargetLabel, string? MemberDocId, string? PropertyName, bool? IsPropertySetter) FormatMethodOperand(IMethod m)
    {
        var decl = m.DeclaringType is not null
            ? SymbolId.ShortTypeName(SymbolId.ForType(m.DeclaringType))
            : string.Empty;
        var methodName = m.IsConstructor ? (m.IsStatic ? ".cctor" : ".ctor") : m.Name;
        var typeArgs = m.TypeArguments.Count > 0
            ? $"<{string.Join(", ", m.TypeArguments.Select(t => SymbolId.ShortTypeName(SymbolId.ForType(t))))}>"
            : string.Empty;
        var parms = string.Join(", ", m.Parameters.Select(p => SymbolId.ShortTypeName(SymbolId.ForType(p.Type))));
        var operand = string.IsNullOrEmpty(decl)
            ? $"{methodName}{typeArgs}({parms})"
            : $"{decl}::{methodName}{typeArgs}({parms})";

        string? propertyName = null;
        bool? isPropertySetter = null;
        if (m.IsAccessor && m.AccessorOwner is IProperty prop)
        {
            propertyName = prop.DeclaringType is not null
                ? $"{prop.DeclaringType.FullName}.{prop.Name}"
                : prop.Name;
            isPropertySetter = prop.Setter?.MetadataToken == m.MetadataToken;
        }

        return (operand, null, SymbolId.ForEntity(m), propertyName, isPropertySetter);
    }

    private static (string? Operand, string? BranchTargetLabel, string? MemberDocId, string? PropertyName, bool? IsPropertySetter) FormatFieldOperand(IField f)
    {
        var decl = f.DeclaringType is not null
            ? SymbolId.ShortTypeName(SymbolId.ForType(f.DeclaringType))
            : string.Empty;
        var operand = string.IsNullOrEmpty(decl) ? f.Name : $"{decl}::{f.Name}";
        return (operand, null, SymbolId.ForEntity(f), null, null);
    }

    private static string? FormatImplicitVarOperand(IMethod method, ILOpCode opCode) =>
        opCode switch
        {
            ILOpCode.Ldarg_0 => FormatArgName(method, 0),
            ILOpCode.Ldarg_1 => FormatArgName(method, 1),
            ILOpCode.Ldarg_2 => FormatArgName(method, 2),
            ILOpCode.Ldarg_3 => FormatArgName(method, 3),
            ILOpCode.Ldloc_0 or ILOpCode.Stloc_0 => "V_0",
            ILOpCode.Ldloc_1 or ILOpCode.Stloc_1 => "V_1",
            ILOpCode.Ldloc_2 or ILOpCode.Stloc_2 => "V_2",
            ILOpCode.Ldloc_3 or ILOpCode.Stloc_3 => "V_3",
            _ => null
        };

    private static bool IsArgumentOpCode(ILOpCode opCode) =>
        opCode is ILOpCode.Ldarg or ILOpCode.Ldarg_s or ILOpCode.Ldarga or ILOpCode.Ldarga_s or ILOpCode.Starg or ILOpCode.Starg_s;

    private static string FormatArgName(IMethod method, int index)
    {
        if (!method.IsStatic)
        {
            if (index == 0)
                return "this";
            var paramIdx = index - 1;
            if (paramIdx >= 0 && paramIdx < method.Parameters.Count)
                return method.Parameters[paramIdx].Name;
        }
        else if (index >= 0 && index < method.Parameters.Count)
        {
            return method.Parameters[index].Name;
        }

        return $"arg_{index}";
    }

    private static string EscapeAndTruncateString(string value)
    {
        var sb = new StringBuilder(Math.Min(value.Length, MaxStringLiteralLength) + 4);
        sb.Append('"');
        var count = 0;
        var truncated = false;

        foreach (var ch in value)
        {
            if (count >= MaxStringLiteralLength)
            {
                truncated = true;
                break;
            }

            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    sb.Append(char.IsControl(ch) ? $"\\u{(int)ch:X4}" : ch);
                    break;
            }
            count++;
        }

        if (truncated)
            sb.Append("...");

        sb.Append('"');
        return sb.ToString();
    }

    private static int? MapCSharpLine(List<SequencePointEntry> sequencePoints, int byteOffset)
    {
        if (sequencePoints.Count == 0)
            return null;

        SequencePointEntry? bestPreceding = null;
        foreach (var sp in sequencePoints)
        {
            if (sp.IlOffset <= byteOffset && byteOffset < sp.IlEndOffset)
                return sp.StartLine;

            if (sp.IlOffset <= byteOffset)
                bestPreceding = sp;
            else
                break;
        }

        return bestPreceding?.StartLine;
    }

    private static List<IlInstructionLine> SliceInstructions(
        List<IlInstructionLine> allInstructions,
        IlViewRequest request,
        int context,
        int limit)
    {
        if (allInstructions.Count == 0)
            return [];

        if (request.CSharpLine is { } targetLine)
        {
            var matchedIndices = new List<int>();
            for (var i = 0; i < allInstructions.Count; i++)
            {
                if (allInstructions[i].CSharpLine == targetLine)
                    matchedIndices.Add(i);
            }

            if (matchedIndices.Count == 0)
            {
                int? nearestLine = null;
                var bestDist = int.MaxValue;
                foreach (var instr in allInstructions)
                {
                    if (instr.CSharpLine is { } ln)
                    {
                        var dist = Math.Abs(ln - targetLine);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            nearestLine = ln;
                        }
                    }
                }

                if (nearestLine is { } nl)
                {
                    for (var i = 0; i < allInstructions.Count; i++)
                    {
                        if (allInstructions[i].CSharpLine == nl)
                            matchedIndices.Add(i);
                    }
                }
            }

            if (matchedIndices.Count > 0)
            {
                var startIdx = Math.Max(0, matchedIndices[0] - context);
                var endIdx = Math.Min(allInstructions.Count - 1, matchedIndices[^1] + context);
                return TakeRange(allInstructions, startIdx, endIdx, limit);
            }
        }

        if (request.StartOffset is not null || request.EndOffset is not null)
        {
            var minOff = request.StartOffset ?? 0;
            var maxOff = request.EndOffset ?? int.MaxValue;
            return allInstructions
                .Where(i => i.ByteOffset >= minOff && i.ByteOffset <= maxOff)
                .Take(limit)
                .ToList();
        }

        if (request.StartIndex is not null || request.EndIndex is not null)
        {
            var startIdx = Math.Max(0, request.StartIndex ?? 0);
            var endIdx = Math.Min(allInstructions.Count - 1, request.EndIndex ?? (allInstructions.Count - 1));
            return TakeRange(allInstructions, startIdx, endIdx, limit);
        }

        return allInstructions.Take(limit).ToList();
    }

    private static List<IlInstructionLine> TakeRange(
        List<IlInstructionLine> allInstructions,
        int startIdx,
        int endIdx,
        int limit)
    {
        if (startIdx > endIdx || startIdx >= allInstructions.Count)
            return [];

        var count = Math.Min(endIdx - startIdx + 1, limit);
        var slice = new List<IlInstructionLine>(count);
        for (var i = startIdx; i < startIdx + count; i++)
            slice.Add(allInstructions[i]);
        return slice;
    }

    private static List<PatternStep> ParsePattern(string pattern)
    {
        var steps = new List<PatternStep>();
        var rawSteps = pattern.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var raw in rawSteps)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            if (trimmed == "*")
            {
                steps.Add(new SingleWildcardStep());
            }
            else if (trimmed == "...")
            {
                steps.Add(new GapWildcardStep(DefaultGapMax));
            }
            else if (trimmed.StartsWith("..", StringComparison.Ordinal) &&
                     int.TryParse(trimmed[2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var gapMax) &&
                     gapMax >= 0)
            {
                steps.Add(new GapWildcardStep(gapMax));
            }
            else
            {
                var terms = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (terms.Length > 0)
                    steps.Add(new InstructionMatchStep(terms));
            }
        }

        return steps;
    }

    private static bool TryMatchAt(
        IReadOnlyList<IlInstructionLine> instructions,
        int instrIdx,
        List<PatternStep> steps,
        int stepIdx,
        out int matchEndIdx)
    {
        if (stepIdx >= steps.Count)
        {
            matchEndIdx = instrIdx - 1;
            return true;
        }

        var step = steps[stepIdx];
        if (step is GapWildcardStep gap)
        {
            var maxSkip = Math.Min(gap.MaxGap, instructions.Count - instrIdx);
            for (var skip = 0; skip <= maxSkip; skip++)
            {
                if (TryMatchAt(instructions, instrIdx + skip, steps, stepIdx + 1, out matchEndIdx))
                {
                    if (matchEndIdx < instrIdx)
                        matchEndIdx = instrIdx;
                    return true;
                }
            }

            matchEndIdx = -1;
            return false;
        }

        if (instrIdx >= instructions.Count)
        {
            matchEndIdx = -1;
            return false;
        }

        var matched = step switch
        {
            SingleWildcardStep => true,
            InstructionMatchStep ims => MatchesInstructionStep(instructions[instrIdx], ims.Terms),
            _ => false
        };

        if (!matched)
        {
            matchEndIdx = -1;
            return false;
        }

        if (stepIdx == steps.Count - 1)
        {
            matchEndIdx = instrIdx;
            return true;
        }

        return TryMatchAt(instructions, instrIdx + 1, steps, stepIdx + 1, out matchEndIdx);
    }

    private static bool MatchesInstructionStep(IlInstructionLine instr, string[] terms)
    {
        var first = terms[0];
        var termStart = 0;

        if (IsOpcodeOrFamilyToken(first))
        {
            if (!MatchesOpCodeToken(instr.OpCode, first))
                return false;
            termStart = 1;
        }

        for (var i = termStart; i < terms.Length; i++)
        {
            var term = terms[i];
            var inFormatted = instr.Formatted.Contains(term, StringComparison.OrdinalIgnoreCase);
            var inDocId = instr.MemberDocId?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
            var inProp = instr.PropertyName?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
            if (!inFormatted && !inDocId && !inProp)
                return false;
        }

        return true;
    }

    private static bool IsOpcodeOrFamilyToken(string token) =>
        KnownOpCodes.Contains(token) || OpcodeFamilyTokens.Contains(token);

    private static bool MatchesOpCodeToken(string actualOpCode, string patternToken)
    {
        if (patternToken.Equals("call*", StringComparison.OrdinalIgnoreCase))
            return actualOpCode.Equals("call", StringComparison.OrdinalIgnoreCase) ||
                   actualOpCode.Equals("callvirt", StringComparison.OrdinalIgnoreCase);

        if (actualOpCode.Equals(patternToken, StringComparison.OrdinalIgnoreCase))
            return true;

        return OpcodeFamilyTokens.Contains(patternToken) &&
               actualOpCode.StartsWith(patternToken + ".", StringComparison.OrdinalIgnoreCase);
    }
}
