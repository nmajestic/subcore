using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Defs;

public sealed record DefFieldUsageResult(
    bool Ok,
    string Query,
    string BuildKey,
    string? ResolvedFieldId,
    string? ResolvedFieldDisplay,
    string? FieldType,
    IReadOnlyList<string> Results,
    int DirectCount,
    int IndirectCount,
    int Total,
    int LeftOut,
    string? Breakdown,
    string? Hint,
    string? Error = null);

public static class DefFieldUsageService
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;

    private const string LoadAliasAttributeId = "T:Verse.LoadAliasAttribute";

    private static readonly string[] CallEdgeKinds = [EdgeKinds.Call, EdgeKinds.CallVirt, EdgeKinds.Delegate];
    private static readonly string[] PolymorphicCallEdgeKinds = [EdgeKinds.CallVirt, EdgeKinds.Delegate];
    private static readonly string[] OverrideEdgeKinds = [EdgeKinds.Override, EdgeKinds.Implements];

    private static readonly HashSet<string> ExcludedHelperNames = new(StringComparer.Ordinal)
    {
        ".ctor",
        ".cctor",
        "ExposeData",
        "ConfigErrors",
        "ResolveReferences",
        "PostLoad"
    };

    public static DefFieldUsageResult FindUsage(
        SourceIndexHandle handle,
        string target,
        string? namespaceFilter = null,
        int limit = DefaultLimit,
        bool includeMods = false)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (string.IsNullOrWhiteSpace(target))
            return NotFoundResult(target ?? string.Empty, handle.BuildKey, "Target is required.");

        var trimmedTarget = target.Trim();
        var clampedLimit = Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);
        var nsFilter = string.IsNullOrWhiteSpace(namespaceFilter) ? null : namespaceFilter.Trim();

        var conns = new List<SqliteConnection>(2);
        try
        {
            conns.Add(SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true));
            if (includeMods &&
                !string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) &&
                File.Exists(handle.ModsSymbolsDbPath))
            {
                conns.Add(SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true));
            }

            var resolvedField = ResolveField(conns, trimmedTarget);
            if (resolvedField is null)
            {
                return NotFoundResult(
                    trimmedTarget,
                    handle.BuildKey,
                    $"Def field '{trimmedTarget}' was not found in the symbol graph.");
            }

            var directEdges = SymbolQueryStore.QueryEdgesByTarget(conns, [resolvedField.Id], [EdgeKinds.FieldRead]);
            var directReaderIds = new HashSet<string>(StringComparer.Ordinal);
            var directHits = new List<(string SourceId, string? ViaCompilerGenerated)>();

            foreach (var edge in directEdges)
            {
                if (directReaderIds.Add(edge.SourceId))
                    directHits.Add((edge.SourceId, edge.ViaCompilerGenerated));
            }

            var directMemberMap = SymbolQueryStore.LoadMembersByIds(conns, directHits.Select(h => h.SourceId).Distinct(StringComparer.Ordinal).ToList());
            var baseTypeCache = new Dictionary<string, string?>(StringComparer.Ordinal);

            var wrappers = new List<(MemberInfo Wrapper, string WrapperLabel)>();
            foreach (var hit in directHits)
            {
                if (!directMemberMap.TryGetValue(hit.SourceId, out var member))
                    continue;

                if (IsQualifyingWrapper(conns, member, resolvedField.TypeId, baseTypeCache))
                {
                    var label = $"{SymbolId.StripArity(member.DeclaringName)}.{FriendlyWrapperName(member.Name)}";
                    wrappers.Add((member, label));
                }
            }

            // Deterministic wrapper order when deduplicating indirect callers reached via multiple wrappers.
            wrappers.Sort((a, b) => string.Compare(a.WrapperLabel, b.WrapperLabel, StringComparison.OrdinalIgnoreCase));

            var indirectByCaller = new Dictionary<string, (string WrapperLabel, string? ViaCompilerGenerated)>(StringComparer.Ordinal);
            foreach (var (wrapper, wrapperLabel) in wrappers)
            {
                var incoming = SymbolQueryStore.QueryEdgesByTarget(conns, [wrapper.Id], CallEdgeKinds);
                foreach (var edge in incoming)
                {
                    if (edge.SourceId == wrapper.Id || directReaderIds.Contains(edge.SourceId))
                        continue;

                    indirectByCaller.TryAdd(edge.SourceId, (wrapperLabel, edge.ViaCompilerGenerated));
                }

                var ancestorIds = DiscoverOverrideAncestors(conns, wrapper.Id);
                if (ancestorIds.Count > 0)
                {
                    var baseIncoming = SymbolQueryStore.QueryEdgesByTarget(conns, ancestorIds, PolymorphicCallEdgeKinds);
                    foreach (var edge in baseIncoming)
                    {
                        if (edge.SourceId == wrapper.Id || directReaderIds.Contains(edge.SourceId))
                            continue;

                        indirectByCaller.TryAdd(edge.SourceId, (wrapperLabel, edge.ViaCompilerGenerated));
                    }
                }
            }

            var allNodeIds = directHits.Select(h => h.SourceId)
                .Concat(indirectByCaller.Keys)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var memberMap = SymbolQueryStore.LoadMembersByIds(conns, allNodeIds);
            var typeMap = SymbolQueryStore.LoadTypesByIds(conns, allNodeIds);

            var directEntries = new List<(string Display, string Line, string Namespace)>();
            foreach (var (sourceId, viaGen) in directHits)
            {
                if (!TryDescribeSymbol(sourceId, memberMap, typeMap, out var ns, out var display, out var loc))
                    continue;
                if (!SymbolQueryFormatting.MatchesNamespace(ns, nsFilter))
                    continue;

                var viaSuffix = FormatViaGenSuffix(viaGen);
                var line = $"direct | {display}{viaSuffix} — {loc}";
                directEntries.Add((display, line, ns));
            }

            var indirectEntries = new List<(string Display, string Line, string Namespace)>();
            foreach (var (callerId, (wrapperLabel, viaGen)) in indirectByCaller)
            {
                if (!TryDescribeSymbol(callerId, memberMap, typeMap, out var ns, out var display, out var loc))
                    continue;
                if (!SymbolQueryFormatting.MatchesNamespace(ns, nsFilter))
                    continue;

                var viaSuffix = FormatViaGenSuffix(viaGen);
                var line = $"via {wrapperLabel} | {display}{viaSuffix} — {loc}";
                indirectEntries.Add((display, line, ns));
            }

            directEntries.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
            indirectEntries.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));

            var directCount = directEntries.Count;
            var indirectCount = indirectEntries.Count;
            var total = directCount + indirectCount;

            var allEntries = new List<(string Line, string Namespace)>(total);
            foreach (var entry in directEntries)
                allEntries.Add((entry.Line, entry.Namespace));
            foreach (var entry in indirectEntries)
                allEntries.Add((entry.Line, entry.Namespace));

            var capped = total <= clampedLimit
                ? allEntries.Select(e => e.Line).ToList()
                : allEntries.Take(clampedLimit).Select(e => e.Line).ToList();

            var leftOut = Math.Max(0, total - capped.Count);
            var breakdown = leftOut > 0
                ? $"{SymbolQueryFormatting.FormatBreakdown(allEntries.Select(e => e.Namespace))} | direct: {directCount.ToString(CultureInfo.InvariantCulture)}, indirect: {indirectCount.ToString(CultureInfo.InvariantCulture)}"
                : null;
            var hint = leftOut > 0
                ? $"Showing {capped.Count} of {total} readers ({leftOut} omitted). Narrow with namespace_filter or inspect one reader with subcore_src(action='source')."
                : null;

            var fieldType = resolvedField.ReturnTypeName
                ?? (resolvedField.ReturnTypeId is not null ? SymbolId.ShortTypeName(resolvedField.ReturnTypeId) : null);

            return new DefFieldUsageResult(
                Ok: true,
                Query: trimmedTarget,
                BuildKey: handle.BuildKey,
                ResolvedFieldId: resolvedField.Id,
                ResolvedFieldDisplay: $"{resolvedField.DeclaringFullName}.{resolvedField.Name}",
                FieldType: fieldType,
                Results: capped,
                DirectCount: directCount,
                IndirectCount: indirectCount,
                Total: total,
                LeftOut: leftOut,
                Breakdown: breakdown,
                Hint: hint);
        }
        finally
        {
            foreach (var conn in conns)
                conn.Dispose();
        }
    }

    private static DefFieldUsageResult NotFoundResult(string query, string buildKey, string error) =>
        new(
            Ok: false,
            Query: query,
            BuildKey: buildKey,
            ResolvedFieldId: null,
            ResolvedFieldDisplay: null,
            FieldType: null,
            Results: [],
            DirectCount: 0,
            IndirectCount: 0,
            Total: 0,
            LeftOut: 0,
            Breakdown: null,
            Hint: "Use def fields <DefType> or src find to inspect valid field names.",
            Error: error);

    private static FieldInfo? ResolveField(IReadOnlyList<SqliteConnection> conns, string target)
    {
        if (target.StartsWith("F:", StringComparison.Ordinal))
        {
            var exact = QueryFieldById(conns, target);
            if (exact is not null)
                return exact;
        }

        var body = target.StartsWith("F:", StringComparison.Ordinal) ? target[2..] : target;
        var lastDot = body.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= body.Length - 1)
            return null;

        var typePart = body[..lastDot];
        var fieldPart = body[(lastDot + 1)..];

        var candidateTypes = ResolveCandidateTypes(conns, typePart);
        foreach (var type in candidateTypes)
        {
            var chain = GetInheritanceChain(conns, type);

            foreach (var chainTypeId in chain)
            {
                var directField = QueryFieldOnTypeByName(conns, chainTypeId, fieldPart);
                if (directField is not null)
                    return directField;
            }

            foreach (var chainTypeId in chain)
            {
                var aliasField = QueryFieldOnTypeByLoadAlias(conns, chainTypeId, fieldPart);
                if (aliasField is not null)
                    return aliasField;
            }
        }

        return null;
    }

    private static List<TypeHeader> ResolveCandidateTypes(IReadOnlyList<SqliteConnection> conns, string typePart)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<TypeHeader>();

        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, full_name, name, namespace, base_type_id
                FROM types
                WHERE id = $t OR id = 'T:' || $t;
                """;
            cmd.Parameters.AddWithValue("$t", typePart);
            ReadTypeHeadersInto(cmd, seen, results);
        }

        if (results.Count > 0)
            return results;

        var normalized = typePart.Replace('+', '.');
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, full_name, name, namespace, base_type_id
                FROM types
                WHERE full_name = $t COLLATE NOCASE
                   OR REPLACE(full_name, '+', '.') = $norm COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$t", typePart);
            cmd.Parameters.AddWithValue("$norm", normalized);
            ReadTypeHeadersInto(cmd, seen, results);
        }

        if (results.Count > 0)
            return results;

        foreach (var prefix in new[] { "Verse.", "RimWorld." })
        {
            var qualified = prefix + typePart;
            foreach (var conn in conns)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT id, full_name, name, namespace, base_type_id
                    FROM types
                    WHERE full_name = $q COLLATE NOCASE;
                    """;
                cmd.Parameters.AddWithValue("$q", qualified);
                ReadTypeHeadersInto(cmd, seen, results);
            }

            if (results.Count > 0)
                return results;
        }

        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, full_name, name, namespace, base_type_id
                FROM types
                WHERE name = $t COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$t", typePart);
            ReadTypeHeadersInto(cmd, seen, results);
        }

        return results;
    }

    private static List<string> GetInheritanceChain(IReadOnlyList<SqliteConnection> conns, TypeHeader startType)
    {
        var chain = new List<string> { startType.Id };
        var visited = new HashSet<string>(StringComparer.Ordinal) { startType.Id };
        var nextBaseId = startType.BaseTypeId;

        while (!string.IsNullOrEmpty(nextBaseId) && visited.Add(nextBaseId))
        {
            chain.Add(nextBaseId);
            nextBaseId = QueryBaseTypeId(conns, nextBaseId);
        }

        return chain;
    }

    private static string? QueryBaseTypeId(IReadOnlyList<SqliteConnection> conns, string typeId)
    {
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT base_type_id FROM types WHERE id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", typeId);
            var scalar = cmd.ExecuteScalar();
            if (scalar is string baseId)
                return baseId;
        }

        return null;
    }

    private static FieldInfo? QueryFieldById(IReadOnlyList<SqliteConnection> conns, string fieldId)
    {
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.type_id, m.name, m.return_type_id, m.return_type_name, t.full_name
                FROM members m
                JOIN types t ON m.type_id = t.id
                WHERE m.id = $id AND m.kind = $kind
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", fieldId);
            cmd.Parameters.AddWithValue("$kind", MemberKinds.Field);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return ReadFieldInfo(reader);
        }

        return null;
    }

    private static FieldInfo? QueryFieldOnTypeByName(
        IReadOnlyList<SqliteConnection> conns,
        string typeId,
        string fieldName)
    {
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.type_id, m.name, m.return_type_id, m.return_type_name, t.full_name
                FROM members m
                JOIN types t ON m.type_id = t.id
                WHERE m.type_id = $tid AND m.kind = $kind AND m.name = $name COLLATE NOCASE
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$tid", typeId);
            cmd.Parameters.AddWithValue("$kind", MemberKinds.Field);
            cmd.Parameters.AddWithValue("$name", fieldName);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return ReadFieldInfo(reader);
        }

        return null;
    }

    private static FieldInfo? QueryFieldOnTypeByLoadAlias(
        IReadOnlyList<SqliteConnection> conns,
        string typeId,
        string aliasName)
    {
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.type_id, m.name, m.return_type_id, m.return_type_name, t.full_name, a.arguments_json
                FROM members m
                JOIN types t ON m.type_id = t.id
                JOIN attributes a ON a.target_id = m.id
                WHERE m.type_id = $tid
                  AND m.kind = $kind
                  AND a.target_kind = 'member'
                  AND a.attribute_type_id = $attrId;
                """;
            cmd.Parameters.AddWithValue("$tid", typeId);
            cmd.Parameters.AddWithValue("$kind", MemberKinds.Field);
            cmd.Parameters.AddWithValue("$attrId", LoadAliasAttributeId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var argsJson = reader.GetString(6);
                if (AttributeHasAlias(argsJson, aliasName))
                    return ReadFieldInfo(reader);
            }
        }

        return null;
    }

    private static bool AttributeHasAlias(string argumentsJson, string aliasName)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("fixed", out var fixedArr) &&
                fixedArr.ValueKind == JsonValueKind.Array)
            {
                return JsonArrayContainsString(fixedArr, aliasName);
            }

            if (root.ValueKind == JsonValueKind.Array)
                return JsonArrayContainsString(root, aliasName);
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    private static bool JsonArrayContainsString(JsonElement array, string target)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String &&
                string.Equals(item.GetString(), target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsQualifyingWrapper(
        IReadOnlyList<SqliteConnection> conns,
        MemberInfo member,
        string fieldDeclaringTypeId,
        Dictionary<string, string?> baseTypeCache)
    {
        if (member.Name.StartsWith("get_", StringComparison.Ordinal))
            return true;

        if (member.Kind != MemberKinds.Method || ExcludedHelperNames.Contains(member.Name))
            return false;

        return IsSameOrRelatedType(conns, member.TypeId, fieldDeclaringTypeId, baseTypeCache);
    }

    private static bool IsSameOrRelatedType(
        IReadOnlyList<SqliteConnection> conns,
        string candidateTypeId,
        string fieldDeclaringTypeId,
        Dictionary<string, string?> baseTypeCache)
    {
        if (candidateTypeId == fieldDeclaringTypeId)
            return true;

        if (IsDerivedFrom(conns, candidateTypeId, fieldDeclaringTypeId, baseTypeCache))
            return true;

        return IsDerivedFrom(conns, fieldDeclaringTypeId, candidateTypeId, baseTypeCache);
    }

    private static bool IsDerivedFrom(
        IReadOnlyList<SqliteConnection> conns,
        string typeId,
        string targetAncestorId,
        Dictionary<string, string?> baseTypeCache)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { typeId };
        var current = GetCachedBaseTypeId(conns, typeId, baseTypeCache);

        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            if (current == targetAncestorId)
                return true;

            current = GetCachedBaseTypeId(conns, current, baseTypeCache);
        }

        return false;
    }

    private static string? GetCachedBaseTypeId(
        IReadOnlyList<SqliteConnection> conns,
        string typeId,
        Dictionary<string, string?> cache)
    {
        if (cache.TryGetValue(typeId, out var baseId))
            return baseId;

        baseId = QueryBaseTypeId(conns, typeId);
        cache[typeId] = baseId;
        return baseId;
    }

    private static List<string> DiscoverOverrideAncestors(
        IReadOnlyList<SqliteConnection> conns,
        string memberId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { memberId };
        var frontier = new List<string> { memberId };
        var ancestors = new List<string>();

        while (frontier.Count > 0)
        {
            var edges = SymbolQueryStore.QueryEdgesBySource(conns, frontier, OverrideEdgeKinds);
            var nextFrontier = new List<string>();
            foreach (var edge in edges)
            {
                if (visited.Add(edge.TargetId))
                {
                    ancestors.Add(edge.TargetId);
                    nextFrontier.Add(edge.TargetId);
                }
            }
            frontier = nextFrontier;
        }

        return ancestors;
    }

    private static bool TryDescribeSymbol(
        string id,
        IReadOnlyDictionary<string, MemberInfo> members,
        IReadOnlyDictionary<string, TypeInfo> types,
        out string ns,
        out string display,
        out string loc)
    {
        if (members.TryGetValue(id, out var m))
        {
            ns = m.DeclaringNamespace;
            display = $"{m.DeclaringFullName}.{m.Signature}";
            loc = SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            return true;
        }

        if (types.TryGetValue(id, out var t))
        {
            ns = t.Namespace;
            display = t.FullName;
            loc = SymbolQueryFormatting.FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
            return true;
        }

        ns = string.Empty;
        display = string.Empty;
        loc = string.Empty;
        return false;
    }

    private static string FriendlyWrapperName(string name) =>
        name.StartsWith("get_", StringComparison.Ordinal) ? name[4..] : name;

    private static string FormatViaGenSuffix(string? viaCompilerGenerated) =>
        !string.IsNullOrEmpty(viaCompilerGenerated) ? $" via {viaCompilerGenerated}" : string.Empty;

    private static void ReadTypeHeadersInto(
        SqliteCommand cmd,
        HashSet<string> seen,
        List<TypeHeader> targetList)
    {
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            if (!seen.Add(id))
                continue;

            targetList.Add(new TypeHeader(
                Id: id,
                FullName: reader.GetString(1),
                Name: reader.GetString(2),
                Namespace: reader.GetString(3),
                BaseTypeId: reader.IsDBNull(4) ? null : reader.GetString(4)));
        }
    }

    private static FieldInfo ReadFieldInfo(SqliteDataReader r) =>
        new(
            Id: r.GetString(0),
            TypeId: r.GetString(1),
            Name: r.GetString(2),
            ReturnTypeId: r.IsDBNull(3) ? null : r.GetString(3),
            ReturnTypeName: r.IsDBNull(4) ? null : r.GetString(4),
            DeclaringFullName: r.GetString(5));

    private sealed record FieldInfo(
        string Id,
        string TypeId,
        string Name,
        string? ReturnTypeId,
        string? ReturnTypeName,
        string DeclaringFullName);

    private sealed record TypeHeader(
        string Id,
        string FullName,
        string Name,
        string Namespace,
        string? BaseTypeId);
}
