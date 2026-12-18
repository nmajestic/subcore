using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

internal sealed record TypeInfo(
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
    string? DeclaringTypeId,
    string? SourceFile,
    int? StartLine,
    int? EndLine);

internal sealed record MemberInfo(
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
    string? SourceFile,
    int? StartLine,
    int? EndLine,
    string DeclaringFullName,
    string DeclaringNamespace,
    string DeclaringName);

internal static class SymbolQueryStore
{
    private const int MaxSqliteInParameters = 500;

    internal static List<string> QueryTypeInterfaces(IReadOnlyList<SqliteConnection> conns, string typeId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT interface_id FROM type_interfaces WHERE type_id = $type_id;";
            cmd.Parameters.AddWithValue("$type_id", typeId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var iface = SymbolId.StripPrefix(reader.GetString(0));
                if (seen.Add(iface))
                    list.Add(iface);
            }
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    internal static List<string> QueryTargetAttributes(IReadOnlyList<SqliteConnection> conns, string targetId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT attribute_type_id FROM attributes WHERE target_id = $target_id;";
            cmd.Parameters.AddWithValue("$target_id", targetId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var shortName = SymbolId.ShortTypeName(reader.GetString(0));
                if (shortName.Length > "Attribute".Length &&
                    shortName.EndsWith("Attribute", StringComparison.Ordinal))
                {
                    shortName = shortName[..^"Attribute".Length];
                }
                var formatted = $"[{shortName}]";
                if (seen.Add(formatted))
                    list.Add(formatted);
            }
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    internal static List<MemberInfo> QueryTypeMembers(IReadOnlyList<SqliteConnection> conns, string typeId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<MemberInfo>();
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
                WHERE m.type_id = $type_id;
                """;
            cmd.Parameters.AddWithValue("$type_id", typeId);
            ReadMembersInto(cmd, seen, list);
        }
        return list;
    }

    internal static List<TypeInfo> QueryDirectSubtypes(IReadOnlyList<SqliteConnection> conns, IReadOnlyList<string> typeIds)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<TypeInfo>();
        if (typeIds.Count == 0)
            return list;

        foreach (var conn in conns)
        {
            for (var offset = 0; offset < typeIds.Count; offset += MaxSqliteInParameters)
            {
                var count = Math.Min(MaxSqliteInParameters, typeIds.Count - offset);
                var inClause = BuildInClause("$t", count);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                           is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                           source_file, start_line, end_line
                    FROM types
                    WHERE base_type_id IN ({inClause});
                    """;
                AddInParameters(cmd, "$t", typeIds, offset, count);
                ReadTypesInto(cmd, seen, list);
            }

            for (var offset = 0; offset < typeIds.Count; offset += MaxSqliteInParameters)
            {
                var count = Math.Min(MaxSqliteInParameters, typeIds.Count - offset);
                var inClause = BuildInClause("$t", count);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT t.id, t.assembly, t.namespace, t.name, t.full_name, t.kind, t.accessibility,
                           t.is_abstract, t.is_sealed, t.is_static, t.base_type_id, t.declaring_type_id,
                           t.source_file, t.start_line, t.end_line
                    FROM type_interfaces ti
                    JOIN types t ON ti.type_id = t.id
                    WHERE ti.interface_id IN ({inClause});
                    """;
                AddInParameters(cmd, "$t", typeIds, offset, count);
                ReadTypesInto(cmd, seen, list);
            }
        }

        return list;
    }

    internal static List<EdgeRow> QueryEdgesByTarget(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> targetIds,
        IReadOnlyList<string> kinds) =>
        QueryEdges(conns, "target_id", targetIds, kinds);

    internal static List<EdgeRow> QueryEdgesBySource(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> sourceIds,
        IReadOnlyList<string> kinds) =>
        QueryEdges(conns, "source_id", sourceIds, kinds);

    private static List<EdgeRow> QueryEdges(
        IReadOnlyList<SqliteConnection> conns,
        string columnName,
        IReadOnlyList<string> ids,
        IReadOnlyList<string> kinds)
    {
        var list = new List<EdgeRow>();
        if (ids.Count == 0 || kinds.Count == 0)
            return list;

        var seen = new HashSet<(string SourceId, string TargetId, string Kind)>();
        var idChunkSize = Math.Max(1, MaxSqliteInParameters - kinds.Count);
        var kindClause = BuildInClause("$k", kinds.Count);

        foreach (var conn in conns)
        {
            for (var offset = 0; offset < ids.Count; offset += idChunkSize)
            {
                var count = Math.Min(idChunkSize, ids.Count - offset);
                var idClause = BuildInClause("$id", count);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT source_id, target_id, kind, via_compiler_generated
                    FROM edges
                    WHERE {columnName} IN ({idClause})
                      AND kind IN ({kindClause});
                    """;
                AddInParameters(cmd, "$id", ids, offset, count);
                AddInParameters(cmd, "$k", kinds);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var sourceId = reader.GetString(0);
                    var targetId = reader.GetString(1);
                    var kind = reader.GetString(2);
                    var via = reader.IsDBNull(3) ? null : reader.GetString(3);
                    if (seen.Add((sourceId, targetId, kind)))
                        list.Add(new EdgeRow(sourceId, targetId, kind, via));
                }
            }
        }

        return list;
    }

    internal static List<AttributeRow> QueryAttributeUsages(IReadOnlyList<SqliteConnection> conns, string attributeTypeId)
    {
        var list = new List<AttributeRow>();
        var seen = new HashSet<(string TargetId, string AttributeTypeId)>();
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT target_id, target_kind, attribute_type_id, arguments_json
                FROM attributes
                WHERE attribute_type_id = $attr;
                """;
            cmd.Parameters.AddWithValue("$attr", attributeTypeId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var targetId = reader.GetString(0);
                var targetKind = reader.GetString(1);
                var attrTypeId = reader.GetString(2);
                var argsJson = reader.GetString(3);
                if (seen.Add((targetId, attrTypeId)))
                    list.Add(new AttributeRow(targetId, targetKind, attrTypeId, argsJson));
            }
        }
        return list;
    }

    internal static Dictionary<string, MemberInfo> LoadMembersByIds(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> ids)
    {
        var map = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
        if (ids.Count == 0)
            return map;

        foreach (var conn in conns)
        {
            for (var offset = 0; offset < ids.Count; offset += MaxSqliteInParameters)
            {
                var count = Math.Min(MaxSqliteInParameters, ids.Count - offset);
                var inClause = BuildInClause("$id", count);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT m.id, m.type_id, m.assembly, m.kind, m.name, m.signature,
                           m.return_type_id, m.return_type_name, m.accessibility,
                           m.is_static, m.is_virtual, m.is_override, m.is_abstract,
                           m.source_file, m.start_line, m.end_line,
                           t.full_name, t.namespace, t.name
                    FROM members m
                    JOIN types t ON m.type_id = t.id
                    WHERE m.id IN ({inClause});
                    """;
                AddInParameters(cmd, "$id", ids, offset, count);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var m = ReadMemberInfo(reader);
                    map.TryAdd(m.Id, m);
                }
            }
        }

        return map;
    }

    internal static Dictionary<string, TypeInfo> LoadTypesByIds(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> ids)
    {
        var map = new Dictionary<string, TypeInfo>(StringComparer.Ordinal);
        if (ids.Count == 0)
            return map;

        foreach (var conn in conns)
        {
            for (var offset = 0; offset < ids.Count; offset += MaxSqliteInParameters)
            {
                var count = Math.Min(MaxSqliteInParameters, ids.Count - offset);
                var inClause = BuildInClause("$id", count);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT id, assembly, namespace, name, full_name, kind, accessibility,
                           is_abstract, is_sealed, is_static, base_type_id, declaring_type_id,
                           source_file, start_line, end_line
                    FROM types
                    WHERE id IN ({inClause});
                    """;
                AddInParameters(cmd, "$id", ids, offset, count);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var t = ReadTypeInfo(reader);
                    map.TryAdd(t.Id, t);
                }
            }
        }

        return map;
    }

    internal static string FindTopLevelTypeId(IReadOnlyList<SqliteConnection> conns, string typeId)
    {
        var current = typeId;
        var visited = new HashSet<string>(StringComparer.Ordinal);

        while (visited.Add(current))
        {
            string? declaringTypeId = null;
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT declaring_type_id FROM types WHERE id = $id LIMIT 1;";
                cmd.Parameters.AddWithValue("$id", current);
                declaringTypeId = cmd.ExecuteScalar() as string;
                if (declaringTypeId is not null)
                    break;
            }

            if (string.IsNullOrEmpty(declaringTypeId))
                return current;
            current = declaringTypeId;
        }

        return current;
    }

    internal static string EscapeLike(string value) =>
        SqliteSchemaHelper.EscapeLike(value);

    private static string BuildInClause(string prefix, int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(i => $"{prefix}{i}"));

    private static void AddInParameters(SqliteCommand cmd, string prefix, IReadOnlyList<string> values) =>
        AddInParameters(cmd, prefix, values, 0, values.Count);

    private static void AddInParameters(SqliteCommand cmd, string prefix, IReadOnlyList<string> values, int offset, int count)
    {
        for (var i = 0; i < count; i++)
            cmd.Parameters.AddWithValue($"{prefix}{i}", values[offset + i]);
    }

    internal static void ReadTypesInto(
        SqliteCommand cmd,
        HashSet<string> seen,
        List<TypeInfo> targetList,
        string? nsFilter = null)
    {
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = ReadTypeInfo(reader);
            if (!seen.Add(row.Id))
                continue;
            if (!SymbolQueryFormatting.MatchesNamespace(row.Namespace, nsFilter))
                continue;
            targetList.Add(row);
        }
    }

    internal static void ReadMembersInto(
        SqliteCommand cmd,
        HashSet<string> seen,
        List<MemberInfo> targetList,
        string? nsFilter = null)
    {
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = ReadMemberInfo(reader);
            if (!seen.Add(row.Id))
                continue;
            if (!SymbolQueryFormatting.MatchesNamespace(row.DeclaringNamespace, nsFilter))
                continue;
            targetList.Add(row);
        }
    }

    internal static TypeInfo ReadTypeInfo(SqliteDataReader r) =>
        new(
            Id: r.GetString(0),
            Assembly: r.GetString(1),
            Namespace: r.GetString(2),
            Name: r.GetString(3),
            FullName: r.GetString(4),
            Kind: r.GetString(5),
            Accessibility: r.GetString(6),
            IsAbstract: r.GetInt32(7) != 0,
            IsSealed: r.GetInt32(8) != 0,
            IsStatic: r.GetInt32(9) != 0,
            BaseTypeId: r.IsDBNull(10) ? null : r.GetString(10),
            DeclaringTypeId: r.IsDBNull(11) ? null : r.GetString(11),
            SourceFile: r.IsDBNull(12) ? null : r.GetString(12),
            StartLine: r.IsDBNull(13) ? null : r.GetInt32(13),
            EndLine: r.IsDBNull(14) ? null : r.GetInt32(14));

    internal static MemberInfo ReadMemberInfo(SqliteDataReader r) =>
        new(
            Id: r.GetString(0),
            TypeId: r.GetString(1),
            Assembly: r.GetString(2),
            Kind: r.GetString(3),
            Name: r.GetString(4),
            Signature: r.GetString(5),
            ReturnTypeId: r.IsDBNull(6) ? null : r.GetString(6),
            ReturnTypeName: r.IsDBNull(7) ? null : r.GetString(7),
            Accessibility: r.GetString(8),
            IsStatic: r.GetInt32(9) != 0,
            IsVirtual: r.GetInt32(10) != 0,
            IsOverride: r.GetInt32(11) != 0,
            IsAbstract: r.GetInt32(12) != 0,
            SourceFile: r.IsDBNull(13) ? null : r.GetString(13),
            StartLine: r.IsDBNull(14) ? null : r.GetInt32(14),
            EndLine: r.IsDBNull(15) ? null : r.GetInt32(15),
            DeclaringFullName: r.GetString(16),
            DeclaringNamespace: r.GetString(17),
            DeclaringName: r.GetString(18));
}
