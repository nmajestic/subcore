using System.Text;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

internal sealed record TypeResolution(IReadOnlyList<TypeInfo> Types, SourceQueryResult? ErrorOrAmbiguous);
internal sealed record MemberResolution(IReadOnlyList<MemberInfo> Members, SourceQueryResult? ErrorOrAmbiguous);

internal static class SymbolResolver
{
    internal static TypeResolution ResolveTypes(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string action,
        string target,
        string? nsFilter,
        int limit)
    {
        var results = new List<TypeInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (SymbolId.IsCanonicalId(target))
        {
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                           is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                           source_file, start_line, end_line
                    FROM types
                    WHERE id = $id OR id = 'T:' || $id;
                    """;
                cmd.Parameters.AddWithValue("$id", target);
                SymbolQueryStore.ReadTypesInto(cmd, seen, results);
            }
        }

        if (results.Count == 0)
        {
            var normalized = target.Replace('+', '.');
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                           is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                           source_file, start_line, end_line
                    FROM types
                    WHERE full_name = $t COLLATE NOCASE
                       OR REPLACE(full_name, '+', '.') = $norm COLLATE NOCASE;
                    """;
                cmd.Parameters.AddWithValue("$t", target);
                cmd.Parameters.AddWithValue("$norm", normalized);
                SymbolQueryStore.ReadTypesInto(cmd, seen, results, nsFilter);
            }
        }

        if (results.Count == 0)
        {
            var includeArity = !target.Contains('`', StringComparison.Ordinal);
            var arityPattern = SymbolQueryStore.EscapeLike(target) + "`%";
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = includeArity
                    ? """
                      SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                             is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                             source_file, start_line, end_line
                      FROM types
                      WHERE name = $t COLLATE NOCASE
                         OR name LIKE $arity ESCAPE '\';
                      """
                    : """
                      SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                             is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                             source_file, start_line, end_line
                      FROM types
                      WHERE name = $t COLLATE NOCASE;
                      """;
                cmd.Parameters.AddWithValue("$t", target);
                if (includeArity)
                    cmd.Parameters.AddWithValue("$arity", arityPattern);
                SymbolQueryStore.ReadTypesInto(cmd, seen, results, nsFilter);
            }
        }

        if (results.Count == 0)
        {
            return new TypeResolution(
                [],
                new SourceQueryResult(
                    Ok: false,
                    Action: action,
                    Query: target,
                    BuildKey: handle.BuildKey,
                    ResolvedTarget: null,
                    Results: [],
                    Total: 0,
                    LeftOut: 0,
                    Hint: $"Try action='find' with target='{target}' to search partial names.",
                    Error: $"Type '{target}' not found."));
        }

        if (results.Count > 1)
        {
            var lines = results
                .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(t => $"{t.Kind} | {t.FullName} — {SymbolQueryFormatting.FormatLocation(t.SourceFile, t.StartLine, t.Assembly)}")
                .ToList();
            var capped = lines.Take(limit).ToList();
            return new TypeResolution(
                [],
                new SourceQueryResult(
                    Ok: true,
                    Action: action,
                    Query: target,
                    BuildKey: handle.BuildKey,
                    ResolvedTarget: null,
                    Results: capped,
                    Total: lines.Count,
                    LeftOut: Math.Max(0, lines.Count - capped.Count),
                    Hint: "Multiple types match. Pass a namespace-qualified full name (e.g. Verse.Pawn) or namespace_filter.",
                    Ambiguous: true));
        }

        return new TypeResolution(results, null);
    }

    internal static MemberResolution ResolveMembers(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string action,
        string target,
        string? nsFilter,
        bool allowMultipleOverloadsOnSameType,
        int limit)
    {
        var matches = new List<MemberInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (SymbolId.IsCanonicalId(target))
        {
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
                    WHERE m.id = $id;
                    """;
                cmd.Parameters.AddWithValue("$id", target);
                SymbolQueryStore.ReadMembersInto(cmd, seen, matches);
            }

            if (matches.Count > 0)
                return new MemberResolution(matches, null);
        }

        var parenIdx = target.IndexOf('(');
        var preParen = parenIdx >= 0 ? target[..parenIdx].TrimEnd() : target;
        var paramSuffix = parenIdx >= 0 ? target[parenIdx..].Trim() : null;

        if (preParen.Contains('.', StringComparison.Ordinal))
        {
            string typePart;
            string memberPart;

            if (preParen.EndsWith("..ctor", StringComparison.OrdinalIgnoreCase))
            {
                typePart = preParen[..^"..ctor".Length];
                memberPart = ".ctor";
            }
            else if (preParen.EndsWith("..cctor", StringComparison.OrdinalIgnoreCase))
            {
                typePart = preParen[..^"..cctor".Length];
                memberPart = ".cctor";
            }
            else
            {
                var lastDot = preParen.LastIndexOf('.');
                typePart = preParen[..lastDot];
                memberPart = preParen[(lastDot + 1)..];
            }

            var typeRes = ResolveTypes(conns, handle, action, typePart, nsFilter, limit);
            if (typeRes.ErrorOrAmbiguous is not null)
            {
                if (typeRes.ErrorOrAmbiguous.Ambiguous)
                    return new MemberResolution([], typeRes.ErrorOrAmbiguous);

                return new MemberResolution(
                    [],
                    new SourceQueryResult(
                        Ok: false,
                        Action: action,
                        Query: target,
                        BuildKey: handle.BuildKey,
                        ResolvedTarget: null,
                        Results: [],
                        Total: 0,
                        LeftOut: 0,
                        Hint: $"Try action='find' with target='{target}' to search partial names.",
                        Error: $"Member '{target}' not found."));
            }

            var declaringType = typeRes.Types[0];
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
                    WHERE m.type_id = $type_id AND m.name = $name COLLATE NOCASE;
                    """;
                cmd.Parameters.AddWithValue("$type_id", declaringType.Id);
                cmd.Parameters.AddWithValue("$name", memberPart);
                SymbolQueryStore.ReadMembersInto(cmd, seen, matches);
            }

            if (matches.Count == 0 && memberPart.Equals(StripArity(declaringType.Name), StringComparison.OrdinalIgnoreCase))
            {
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
                        WHERE m.type_id = $type_id AND m.name = '.ctor';
                        """;
                    cmd.Parameters.AddWithValue("$type_id", declaringType.Id);
                    SymbolQueryStore.ReadMembersInto(cmd, seen, matches);
                }
            }
        }
        else
        {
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
                    WHERE m.name = $name COLLATE NOCASE;
                    """;
                cmd.Parameters.AddWithValue("$name", preParen);
                SymbolQueryStore.ReadMembersInto(cmd, seen, matches, nsFilter);
            }
        }

        if (paramSuffix is not null && matches.Count > 0)
        {
            var normalizedSuffix = StripWhitespace(paramSuffix);
            matches = matches
                .Where(m => MatchesParamSuffix(m, normalizedSuffix))
                .ToList();
        }

        if (matches.Count == 0)
        {
            return new MemberResolution(
                [],
                new SourceQueryResult(
                    Ok: false,
                    Action: action,
                    Query: target,
                    BuildKey: handle.BuildKey,
                    ResolvedTarget: null,
                    Results: [],
                    Total: 0,
                    LeftOut: 0,
                    Hint: $"Try action='find' with target='{target}' to search partial names.",
                    Error: $"Member '{target}' not found."));
        }

        var distinctTypes = matches.Select(m => m.TypeId).Distinct(StringComparer.Ordinal).Count();
        if (distinctTypes > 1)
        {
            var lines = matches
                .OrderBy(m => m.DeclaringFullName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Signature, StringComparer.OrdinalIgnoreCase)
                .Select(m => $"{m.DeclaringFullName}.{m.Signature} — {SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly)}")
                .ToList();
            var capped = lines.Take(limit).ToList();

            return new MemberResolution(
                [],
                new SourceQueryResult(
                    Ok: true,
                    Action: action,
                    Query: target,
                    BuildKey: handle.BuildKey,
                    ResolvedTarget: null,
                    Results: capped,
                    Total: lines.Count,
                    LeftOut: Math.Max(0, lines.Count - capped.Count),
                    Hint: "Multiple types define this member. Qualify as TypeName.MemberName.",
                    Ambiguous: true));
        }

        if (matches.Count > 1 && !allowMultipleOverloadsOnSameType)
        {
            var lines = matches
                .OrderBy(m => m.Signature, StringComparer.OrdinalIgnoreCase)
                .Select(m => $"{m.DeclaringFullName}.{m.Signature} [{m.Id}] — {SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly)}")
                .ToList();
            var capped = lines.Take(limit).ToList();

            return new MemberResolution(
                [],
                new SourceQueryResult(
                    Ok: true,
                    Action: action,
                    Query: target,
                    BuildKey: handle.BuildKey,
                    ResolvedTarget: null,
                    Results: capped,
                    Total: lines.Count,
                    LeftOut: Math.Max(0, lines.Count - capped.Count),
                    Hint: "Multiple overloads match. Pass the exact member ID (e.g. M:...) to disambiguate.",
                    Ambiguous: true));
        }

        return new MemberResolution(matches, null);
    }

    private static bool MatchesParamSuffix(MemberInfo member, string normalizedSuffix)
    {
        var sigParen = member.Signature.IndexOf('(');
        if (sigParen >= 0)
        {
            var sigParams = StripWhitespace(member.Signature[sigParen..]);
            if (sigParams.Equals(normalizedSuffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var idParen = member.Id.IndexOf('(');
        if (idParen >= 0)
        {
            var idParams = StripWhitespace(member.Id[idParen..]);
            if (idParams.Equals(normalizedSuffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string StripWhitespace(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (!char.IsWhiteSpace(ch))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    internal static string StripArity(string name)
    {
        var tick = name.LastIndexOf('`');
        if (tick > 0 && tick < name.Length - 1 && name[(tick + 1)..].All(char.IsDigit))
            return name[..tick];
        return name;
    }
}
