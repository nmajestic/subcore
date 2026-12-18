using System.Text;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

internal static class SymbolLookupQueries
{
    internal static SourceQueryResult ExecuteFind(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? rawKind,
        string? nsFilter,
        int limit)
    {
        var kind = string.IsNullOrWhiteSpace(rawKind) ? null : rawKind.Trim().ToLowerInvariant();
        var searchTypes = kind is null or "type" or TypeKinds.Class or TypeKinds.Struct or TypeKinds.Interface or TypeKinds.Enum or TypeKinds.Delegate;
        var searchMembers = kind is null or MemberKinds.Method or MemberKinds.Constructor or MemberKinds.Field or MemberKinds.Property or MemberKinds.Event;

        if (!searchTypes && !searchMembers)
        {
            return SymbolQueryFormatting.ErrorResult(
                SourceQueryActions.Find,
                target,
                handle.BuildKey,
                $"Invalid kind '{rawKind}'. Expected type, method, constructor, field, property, or event.");
        }

        var escaped = SymbolQueryStore.EscapeLike(target);
        var likePattern = $"%{escaped}%";
        var candidates = new List<(int Rank, string DisplayName, string Line, string Namespace, string Kind)>();

        if (searchTypes)
        {
            var seenTypes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                           is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                           source_file, start_line, end_line
                    FROM types
                    WHERE (id LIKE $pat ESCAPE '\'
                       OR full_name LIKE $pat ESCAPE '\'
                       OR name LIKE $pat ESCAPE '\')
                    """;
                cmd.Parameters.AddWithValue("$pat", likePattern);

                if (kind is not null && kind != "type")
                {
                    cmd.CommandText += " AND kind = $kind";
                    cmd.Parameters.AddWithValue("$kind", kind);
                }

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var row = SymbolQueryStore.ReadTypeInfo(reader);
                    if (!seenTypes.Add(row.Id) || !SymbolQueryFormatting.MatchesNamespace(row.Namespace, nsFilter))
                        continue;

                    var rank = RankTypeMatch(row, target);
                    var loc = SymbolQueryFormatting.FormatLocation(row.SourceFile, row.StartLine, row.Assembly);
                    var line = $"{row.Kind} | {row.FullName} — {loc}";
                    candidates.Add((rank, row.FullName, line, row.Namespace, row.Kind));
                }
            }
        }

        if (searchMembers)
        {
            var seenMembers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT m.id, m.type_id, m.assembly, m.kind, m.name, m.signature,
                           m.return_type_id, m.return_type_name, m.accessibility,
                           m.is_static, m.is_virtual, m.is_override, m.is_abstract,
                           m.source_file, m.start_line, m.end_line,
                           t.full_name, t.namespace, t.name
                    FROM members m
                    JOIN types t ON m.type_id = t.id
                    WHERE (m.id LIKE $pat ESCAPE '\'
                       OR m.name LIKE $pat ESCAPE '\'
                       OR m.signature LIKE $pat ESCAPE '\'
                       OR (t.full_name || '.' || m.name) LIKE $pat ESCAPE '\'
                       OR (t.name || '.' || m.name) LIKE $pat ESCAPE '\')
                    """;
                cmd.Parameters.AddWithValue("$pat", likePattern);

                if (kind is not null)
                {
                    cmd.CommandText += " AND m.kind = $kind";
                    cmd.Parameters.AddWithValue("$kind", kind);
                }

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var row = SymbolQueryStore.ReadMemberInfo(reader);
                    if (!seenMembers.Add(row.Id) || !SymbolQueryFormatting.MatchesNamespace(row.DeclaringNamespace, nsFilter))
                        continue;

                    var rank = RankMemberMatch(row, target);
                    var display = $"{row.DeclaringFullName}.{row.Signature}";
                    var loc = SymbolQueryFormatting.FormatLocation(row.SourceFile, row.StartLine, row.Assembly);
                    var line = $"{row.Kind} | {display} — {loc}";
                    candidates.Add((rank, display, line, row.DeclaringNamespace, row.Kind));
                }
            }
        }

        var ordered = candidates
            .OrderBy(c => c.Rank)
            .ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var lines = ordered.Select(c => c.Line).ToList();

        return SymbolQueryFormatting.CappedSuccess(
            SourceQueryActions.Find,
            target,
            handle.BuildKey,
            resolvedTarget: null,
            lines,
            limit,
            "Narrow with kind, namespace_filter, or a more specific target.",
            () => SymbolQueryFormatting.FormatBreakdown(ordered.Select(c => c.Namespace), ordered.Select(c => c.Kind)));
    }

    internal static SourceQueryResult ExecuteType(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int limit)
    {
        var resolved = SymbolResolver.ResolveTypes(conns, handle, SourceQueryActions.Type, target, nsFilter, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var type = resolved.Types[0];
        var interfaces = SymbolQueryStore.QueryTypeInterfaces(conns, type.Id);
        var attributes = SymbolQueryStore.QueryTargetAttributes(conns, type.Id);
        var members = SymbolQueryStore.QueryTypeMembers(conns, type.Id);
        var propertyNames = new HashSet<string>(
            members.Where(m => m.Kind == MemberKinds.Property).Select(m => m.Name),
            StringComparer.Ordinal);
        var eventNames = new HashSet<string>(
            members.Where(m => m.Kind == MemberKinds.Event).Select(m => m.Name),
            StringComparer.Ordinal);

        var formattedMembers = members
            .Where(m => !IsRedundantAccessor(m, propertyNames, eventNames))
            .OrderBy(m => MemberKindPriority(m.Kind))
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Signature, StringComparer.OrdinalIgnoreCase)
            .Select(FormatOutlineMember)
            .ToList();

        var capped = formattedMembers.Take(limit).ToList();
        var total = formattedMembers.Count;
        var leftOut = Math.Max(0, total - capped.Count);
        var loc = SymbolQueryFormatting.FormatLocation(type.SourceFile, type.StartLine, type.Assembly);
        var hint = leftOut > 0
            ? $"Showing {capped.Count} of {total} members ({leftOut} omitted). Increase limit or use action='find' for a specific member."
            : null;

        var outline = new TypeOutlineResult(
            type.Id,
            type.FullName,
            type.Assembly,
            type.Kind,
            type.Accessibility,
            type.BaseTypeId is not null ? SymbolId.StripPrefix(type.BaseTypeId) : null,
            interfaces,
            attributes,
            loc,
            capped,
            total,
            leftOut);

        return new SourceQueryResult(
            Ok: true,
            Action: SourceQueryActions.Type,
            Query: target,
            BuildKey: handle.BuildKey,
            ResolvedTarget: type.Id,
            Results: capped,
            Total: total,
            LeftOut: leftOut,
            Hint: hint,
            Outline: outline);
    }

    internal static SourceQueryResult ExecuteSource(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        SourceQueryRequest request,
        string? nsFilter,
        int limit)
    {
        TypeInfo? typeTarget = null;
        MemberInfo? memberTarget = null;

        if (request.WholeType)
        {
            var typeRes = SymbolResolver.ResolveTypes(conns, handle, SourceQueryActions.Source, target, nsFilter, limit);
            if (typeRes.ErrorOrAmbiguous is not null)
            {
                if (typeRes.ErrorOrAmbiguous.Ambiguous)
                    return typeRes.ErrorOrAmbiguous;

                var memRes = SymbolResolver.ResolveMembers(
                    conns, handle, SourceQueryActions.Source, target, nsFilter,
                    allowMultipleOverloadsOnSameType: false, limit);
                if (memRes.ErrorOrAmbiguous is not null)
                    return memRes.ErrorOrAmbiguous;

                var declaringTypes = SymbolQueryStore.LoadTypesByIds(conns, [memRes.Members[0].TypeId]);
                if (!declaringTypes.TryGetValue(memRes.Members[0].TypeId, out typeTarget))
                    return SymbolQueryFormatting.ErrorResult(SourceQueryActions.Source, target, handle.BuildKey, $"Declaring type for '{target}' not found.");
            }
            else
            {
                typeTarget = typeRes.Types[0];
            }
        }
        else
        {
            var memRes = SymbolResolver.ResolveMembers(
                conns, handle, SourceQueryActions.Source, target, nsFilter,
                allowMultipleOverloadsOnSameType: false, limit);
            if (memRes.ErrorOrAmbiguous is { Ambiguous: true })
                return memRes.ErrorOrAmbiguous;

            if (memRes.Members.Count > 0)
            {
                memberTarget = memRes.Members[0];
            }
            else
            {
                var typeRes = SymbolResolver.ResolveTypes(conns, handle, SourceQueryActions.Source, target, nsFilter, limit);
                if (typeRes.ErrorOrAmbiguous is not null)
                    return typeRes.ErrorOrAmbiguous;

                typeTarget = typeRes.Types[0];
                if (request.StartLine is null)
                {
                    return SymbolQueryFormatting.ErrorResult(
                        SourceQueryActions.Source,
                        target,
                        handle.BuildKey,
                        $"'{typeTarget.FullName}' is a type. Use action='type' for a compact outline, specify a member (e.g. '{typeTarget.FullName}.MethodName'), pass start_line/end_line, or set whole_type=true.");
                }
            }
        }

        var targetId = memberTarget?.Id ?? typeTarget!.Id;
        var resolvedName = memberTarget is not null
            ? $"{memberTarget.DeclaringFullName}.{memberTarget.Signature}"
            : typeTarget!.FullName;
        var startingTypeId = memberTarget?.TypeId ?? typeTarget!.Id;
        var topLevelTypeId = SymbolQueryStore.FindTopLevelTypeId(conns, startingTypeId);

        var sourceFile = memberTarget?.SourceFile ?? typeTarget?.SourceFile;
        var rowStartLine = memberTarget?.StartLine ?? typeTarget?.StartLine;
        var rowEndLine = memberTarget?.EndLine ?? typeTarget?.EndLine;
        var diskPath = ResolveDiskPath(handle.SourceDir, sourceFile);

        if ((string.IsNullOrWhiteSpace(sourceFile) || rowStartLine is null || rowEndLine is null ||
             diskPath is null || !File.Exists(diskPath)) &&
            handle.EnsureTypeDecompiled is not null)
        {
            // Never hold an open transaction across EnsureTypeDecompiled so WAL writes are visible immediately.
            handle.EnsureTypeDecompiled(topLevelTypeId);

            if (memberTarget is not null)
            {
                var refreshed = SymbolQueryStore.LoadMembersByIds(conns, [memberTarget.Id]);
                if (refreshed.TryGetValue(memberTarget.Id, out var updated))
                {
                    sourceFile = updated.SourceFile;
                    rowStartLine = updated.StartLine;
                    rowEndLine = updated.EndLine;
                }
            }
            else if (typeTarget is not null)
            {
                var refreshed = SymbolQueryStore.LoadTypesByIds(conns, [typeTarget.Id]);
                if (refreshed.TryGetValue(typeTarget.Id, out var updated))
                {
                    sourceFile = updated.SourceFile;
                    rowStartLine = updated.StartLine;
                    rowEndLine = updated.EndLine;
                }
            }

            diskPath = ResolveDiskPath(handle.SourceDir, sourceFile);
        }

        if (string.IsNullOrWhiteSpace(sourceFile) || diskPath is null || !File.Exists(diskPath))
        {
            return SymbolQueryFormatting.ErrorResult(
                SourceQueryActions.Source,
                target,
                handle.BuildKey,
                $"Decompiled source for '{resolvedName}' is not available on disk.",
                resolvedTarget: targetId);
        }

        var allLines = File.ReadAllLines(diskPath);
        if (allLines.Length == 0)
        {
            return SymbolQueryFormatting.ErrorResult(
                SourceQueryActions.Source,
                target,
                handle.BuildKey,
                $"Decompiled source file '{sourceFile}' is empty.",
                resolvedTarget: targetId);
        }

        var defaultStart = Math.Clamp(rowStartLine ?? 1, 1, allLines.Length);
        var defaultEnd = Math.Clamp(rowEndLine ?? allLines.Length, defaultStart, allLines.Length);

        int effectiveStart;
        int effectiveEnd;
        var truncated = false;
        string? hint = null;

        if (request.StartLine is not null || request.EndLine is not null)
        {
            effectiveStart = Math.Clamp(request.StartLine ?? defaultStart, 1, allLines.Length);
            var requestedEnd = request.EndLine ?? Math.Min(effectiveStart + SymbolQueryService.DefaultMemberSourceMaxLines - 1, allLines.Length);
            effectiveEnd = Math.Clamp(requestedEnd, effectiveStart, allLines.Length);
            if (request.EndLine is null && requestedEnd < allLines.Length && effectiveEnd < defaultEnd)
            {
                truncated = true;
                hint = $"Showing lines {effectiveStart}-{effectiveEnd} of {defaultStart}-{defaultEnd}. Pass start_line and end_line to read more.";
            }
        }
        else
        {
            effectiveStart = defaultStart;
            effectiveEnd = defaultEnd;
            var maxLines = request.WholeType ? SymbolQueryService.DefaultWholeTypeSourceMaxLines : SymbolQueryService.DefaultMemberSourceMaxLines;
            if (effectiveEnd - effectiveStart + 1 > maxLines)
            {
                effectiveEnd = effectiveStart + maxLines - 1;
                truncated = true;
                hint = $"Showing lines {effectiveStart}-{effectiveEnd} of {defaultStart}-{defaultEnd}. Pass start_line and end_line to read more.";
            }
        }

        var sliceCount = effectiveEnd - effectiveStart + 1;
        var code = string.Join("\n", allLines[(effectiveStart - 1)..effectiveEnd]);
        var sourceResult = new MemberSourceResult(
            targetId,
            resolvedName,
            sourceFile,
            effectiveStart,
            effectiveEnd,
            sliceCount,
            truncated,
            code);

        return new SourceQueryResult(
            Ok: true,
            Action: SourceQueryActions.Source,
            Query: target,
            BuildKey: handle.BuildKey,
            ResolvedTarget: targetId,
            Results: [$"Source: {sourceFile}:{effectiveStart}-{effectiveEnd}"],
            Total: 1,
            LeftOut: 0,
            Hint: hint,
            Source: sourceResult);
    }

    private static bool IsRedundantAccessor(
        MemberInfo m,
        HashSet<string> propertyNames,
        HashSet<string> eventNames)
    {
        if (m.Kind != MemberKinds.Method)
            return false;

        if (m.Name.StartsWith("get_", StringComparison.Ordinal) ||
            m.Name.StartsWith("set_", StringComparison.Ordinal))
        {
            return propertyNames.Contains(m.Name[4..]);
        }

        if (m.Name.StartsWith("add_", StringComparison.Ordinal))
            return eventNames.Contains(m.Name[4..]);

        if (m.Name.StartsWith("remove_", StringComparison.Ordinal))
            return eventNames.Contains(m.Name[7..]);

        return false;
    }

    private static string FormatOutlineMember(MemberInfo m)
    {
        var modifiers = new StringBuilder();
        modifiers.Append(m.Accessibility).Append(' ');
        if (m.IsStatic)
            modifiers.Append("static ");
        if (m.IsOverride)
            modifiers.Append("override ");
        else if (m.IsVirtual)
            modifiers.Append("virtual ");

        var retSuffix = m.Kind == MemberKinds.Method && !string.IsNullOrEmpty(m.ReturnTypeName)
            ? " -> " + m.ReturnTypeName
            : string.Empty;
        var loc = SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
        return $"{modifiers}{m.Kind} {m.Signature}{retSuffix} — {loc}";
    }

    private static int MemberKindPriority(string kind) => kind switch
    {
        MemberKinds.Field => 0,
        MemberKinds.Property => 1,
        MemberKinds.Event => 2,
        MemberKinds.Constructor => 3,
        MemberKinds.Method => 4,
        _ => 5
    };

    private static int RankTypeMatch(TypeInfo row, string target)
    {
        if (row.Id.Equals(target, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (row.FullName.Equals(target, StringComparison.OrdinalIgnoreCase))
            return 1;
        if (row.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
            return 2;
        if (row.Name.StartsWith(target, StringComparison.OrdinalIgnoreCase) ||
            row.FullName.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            return 3;
        return 4;
    }

    private static int RankMemberMatch(MemberInfo row, string target)
    {
        var fullQualified = $"{row.DeclaringFullName}.{row.Name}";
        var shortQualified = $"{row.DeclaringName}.{row.Name}";

        if (row.Id.Equals(target, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (fullQualified.Equals(target, StringComparison.OrdinalIgnoreCase))
            return 1;
        if (row.Name.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            shortQualified.Equals(target, StringComparison.OrdinalIgnoreCase))
            return 2;
        if (row.Name.StartsWith(target, StringComparison.OrdinalIgnoreCase) ||
            shortQualified.StartsWith(target, StringComparison.OrdinalIgnoreCase) ||
            fullQualified.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            return 3;
        return 4;
    }

    private static string? ResolveDiskPath(string sourceDir, string? sourceFile)
    {
        if (string.IsNullOrWhiteSpace(sourceFile))
            return null;

        var candidate = Path.IsPathRooted(sourceFile)
            ? sourceFile
            : Path.Combine(sourceDir, sourceFile);
        return PathHelpers.IsPathWithinRoot(sourceDir, candidate, allowEqual: false)
            ? Path.GetFullPath(candidate)
            : null;
    }
}
