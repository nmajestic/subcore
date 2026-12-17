using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

public static class SymbolQueryService
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;
    public const int MaxDepth = 4;
    public const int DefaultMemberSourceMaxLines = 250;
    public const int DefaultWholeTypeSourceMaxLines = 400;

    private static readonly string[] CallEdgeKinds = [EdgeKinds.Call, EdgeKinds.CallVirt, EdgeKinds.Delegate];
    private static readonly string[] OverrideEdgeKinds = [EdgeKinds.Override, EdgeKinds.Implements];

    public static SourceQueryResult Query(SourceIndexHandle handle, SourceQueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(request);

        var action = request.Action?.Trim().ToLowerInvariant() ?? string.Empty;
        var rawTarget = request.Target ?? string.Empty;

        if (string.IsNullOrEmpty(action) || !SourceQueryActions.All.Contains(action))
        {
            return ErrorResult(
                action,
                rawTarget,
                handle.BuildKey,
                $"Unknown action '{request.Action}'. Expected one of: {string.Join(", ", SourceQueryActions.All)}.");
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
            return ErrorResult(action, rawTarget, handle.BuildKey, "Target is required.");

        var target = rawTarget.Trim();
        var limit = Math.Clamp(request.Limit <= 0 ? DefaultLimit : request.Limit, 1, MaxLimit);
        var depth = Math.Clamp(request.Depth <= 0 ? 1 : request.Depth, 1, MaxDepth);
        var nsFilter = string.IsNullOrWhiteSpace(request.NamespaceFilter) ? null : request.NamespaceFilter.Trim();

        var conns = new List<SqliteConnection>(2);
        try
        {
            conns.Add(SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true));
            if (request.IncludeMods &&
                !string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) &&
                File.Exists(handle.ModsSymbolsDbPath))
            {
                conns.Add(SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true));
            }

            if (action is SourceQueryActions.Find or SourceQueryActions.Type or SourceQueryActions.Refs)
            {
                var batchTargets = SplitBatchTargets(target);
                if (batchTargets.Count > 1)
                    return ExecuteBatched(conns, handle, action, target, batchTargets, request.Kind, nsFilter, limit);
            }

            return action switch
            {
                SourceQueryActions.Find => ExecuteFind(conns, handle, target, request.Kind, nsFilter, limit),
                SourceQueryActions.Type => ExecuteType(conns, handle, target, nsFilter, limit),
                SourceQueryActions.Callers => ExecuteCallers(conns, handle, target, nsFilter, depth, limit),
                SourceQueryActions.Callees => ExecuteCallees(conns, handle, target, nsFilter, depth, limit),
                SourceQueryActions.Refs => ExecuteRefs(conns, handle, target, request.Kind, nsFilter, limit),
                SourceQueryActions.Overrides => ExecuteOverrides(conns, handle, target, nsFilter, limit),
                SourceQueryActions.Subtypes => ExecuteSubtypes(conns, handle, target, request.Kind, nsFilter, limit),
                SourceQueryActions.Source => ExecuteSource(conns, handle, target, request, nsFilter, limit),
                _ => ErrorResult(action, target, handle.BuildKey, $"Unknown action '{action}'.")
            };
        }
        finally
        {
            foreach (var conn in conns)
                conn.Dispose();
        }
    }

    public static IReadOnlyList<string> SplitBatchTargets(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return [];

        var parts = new List<string>();
        var parenDepth = 0;
        var angleDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        var segmentStart = 0;

        for (var i = 0; i < target.Length; i++)
        {
            switch (target[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    if (parenDepth > 0)
                        parenDepth--;
                    break;
                case '<':
                    angleDepth++;
                    break;
                case '>':
                    if (angleDepth > 0)
                        angleDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    if (bracketDepth > 0)
                        bracketDepth--;
                    break;
                case '{':
                    braceDepth++;
                    break;
                case '}':
                    if (braceDepth > 0)
                        braceDepth--;
                    break;
                case ',' when parenDepth == 0 && angleDepth == 0 && bracketDepth == 0 && braceDepth == 0:
                    var piece = target[segmentStart..i].Trim();
                    if (piece.Length > 0)
                        parts.Add(piece);
                    segmentStart = i + 1;
                    break;
            }
        }

        var tail = target[segmentStart..].Trim();
        if (tail.Length > 0)
            parts.Add(tail);

        return parts;
    }

    private static SourceQueryResult ExecuteBatched(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string action,
        string rawTarget,
        IReadOnlyList<string> targets,
        string? kind,
        string? nsFilter,
        int sharedLimit)
    {
        var rawResults = new List<SourceQueryResult>(targets.Count);
        foreach (var subTarget in targets)
        {
            var subResult = action switch
            {
                SourceQueryActions.Find => ExecuteFind(conns, handle, subTarget, kind, nsFilter, sharedLimit),
                SourceQueryActions.Type => ExecuteType(conns, handle, subTarget, nsFilter, sharedLimit),
                SourceQueryActions.Refs => ExecuteRefs(conns, handle, subTarget, kind, nsFilter, sharedLimit),
                _ => ErrorResult(action, subTarget, handle.BuildKey, $"Batching is not supported for '{action}'."),
            };
            rawResults.Add(subResult);
        }

        var available = rawResults
            .Select(r => r.Ok ? (r.Outline is { } o ? o.Members.Count : r.Results.Count) : 0)
            .ToArray();
        var allocations = AllocateFairCap(available, sharedLimit);

        var cappedBatches = new List<SourceQueryResult>(rawResults.Count);
        var totalAcross = 0;
        var leftOutAcross = 0;
        var anyOk = false;

        for (var i = 0; i < rawResults.Count; i++)
        {
            var r = rawResults[i];
            if (!r.Ok)
            {
                cappedBatches.Add(r);
                continue;
            }

            anyOk = true;
            var cap = allocations[i];
            if (r.Outline is { } o)
            {
                var members = cap >= o.Members.Count ? o.Members : o.Members.Take(cap).ToList();
                var leftOut = Math.Max(0, o.TotalMembers - members.Count);
                var hint = leftOut > 0
                    ? $"Showing {members.Count} of {o.TotalMembers} members ({leftOut} omitted)."
                    : null;
                var trimmedOutline = o with { Members = members, LeftOut = leftOut };
                cappedBatches.Add(r with
                {
                    Results = members,
                    Total = o.TotalMembers,
                    LeftOut = leftOut,
                    Hint = hint,
                    Outline = trimmedOutline,
                });
                totalAcross += o.TotalMembers;
                leftOutAcross += leftOut;
            }
            else
            {
                var items = cap >= r.Results.Count ? r.Results : r.Results.Take(cap).ToList();
                var leftOut = Math.Max(0, r.Total - items.Count);
                var hint = leftOut > 0
                    ? $"Showing {items.Count} of {r.Total} matches ({leftOut} omitted)."
                    : r.Hint;
                cappedBatches.Add(r with
                {
                    Results = items,
                    LeftOut = leftOut,
                    Hint = hint,
                });
                totalAcross += r.Total;
                leftOutAcross += leftOut;
            }
        }

        var batchHint = leftOutAcross > 0
            ? $"Shared limit ({sharedLimit}) capped results across {targets.Count} targets ({leftOutAcross} omitted). Increase limit or query individually."
            : null;

        return new SourceQueryResult(
            Ok: anyOk,
            Action: action,
            Query: rawTarget,
            BuildKey: handle.BuildKey,
            ResolvedTarget: null,
            Results: [],
            Total: totalAcross,
            LeftOut: leftOutAcross,
            Hint: batchHint,
            Error: anyOk ? null : rawResults.FirstOrDefault(r => !r.Ok)?.Error ?? "All batched queries failed.",
            Batches: cappedBatches);
    }

    private static int[] AllocateFairCap(int[] available, int sharedLimit)
    {
        var alloc = new int[available.Length];
        var remaining = Math.Max(0, sharedLimit);

        while (remaining > 0)
        {
            var activeCount = 0;
            for (var i = 0; i < available.Length; i++)
            {
                if (alloc[i] < available[i])
                    activeCount++;
            }

            if (activeCount == 0)
                break;

            var share = Math.Max(1, remaining / activeCount);
            var distributed = 0;
            for (var i = 0; i < available.Length && remaining > 0; i++)
            {
                var deficit = available[i] - alloc[i];
                if (deficit <= 0)
                    continue;

                var grant = Math.Min(Math.Min(share, deficit), remaining);
                alloc[i] += grant;
                remaining -= grant;
                distributed += grant;
            }

            if (distributed == 0)
                break;
        }

        return alloc;
    }

    private static SourceQueryResult ExecuteFind(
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
            return ErrorResult(
                SourceQueryActions.Find,
                target,
                handle.BuildKey,
                $"Invalid kind '{rawKind}'. Expected type, method, constructor, field, property, or event.");
        }

        var escaped = EscapeLike(target);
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
                    var row = ReadTypeInfo(reader);
                    if (!seenTypes.Add(row.Id) || !MatchesNamespace(row.Namespace, nsFilter))
                        continue;

                    var rank = RankTypeMatch(row, target);
                    var loc = FormatLocation(row.SourceFile, row.StartLine, row.Assembly);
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
                    var row = ReadMemberInfo(reader);
                    if (!seenMembers.Add(row.Id) || !MatchesNamespace(row.DeclaringNamespace, nsFilter))
                        continue;

                    var rank = RankMemberMatch(row, target);
                    var display = $"{row.DeclaringFullName}.{row.Signature}";
                    var loc = FormatLocation(row.SourceFile, row.StartLine, row.Assembly);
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

        return CappedSuccess(
            SourceQueryActions.Find,
            target,
            handle.BuildKey,
            resolvedTarget: null,
            lines,
            limit,
            "Narrow with kind, namespace_filter, or a more specific target.",
            () => FormatBreakdown(ordered.Select(c => c.Namespace), ordered.Select(c => c.Kind)));
    }

    private static SourceQueryResult ExecuteType(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int limit)
    {
        var resolved = ResolveTypes(conns, handle, SourceQueryActions.Type, target, nsFilter, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var type = resolved.Types[0];
        var interfaces = QueryTypeInterfaces(conns, type.Id);
        var attributes = QueryTargetAttributes(conns, type.Id);
        var members = QueryTypeMembers(conns, type.Id);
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
        var loc = FormatLocation(type.SourceFile, type.StartLine, type.Assembly);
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

    private static SourceQueryResult ExecuteCallers(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int depth,
        int limit)
    {
        var resolved = ResolveMembers(
            conns, handle, SourceQueryActions.Callers, target, nsFilter,
            allowMultipleOverloadsOnSameType: true, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var resolvedTarget = string.Join(",", resolved.Members.Select(m => m.Id));
        var directSeedIds = ExpandAccessorSeedIds(conns, resolved.Members);
        var ancestorLabels = DiscoverOverrideAncestors(conns, directSeedIds);
        var ordered = TraverseCallGraph(
            conns, directSeedIds, ancestorLabels, incoming: true, depth, nsFilter);

        var lines = ordered.Select(x => x.Line).ToList();
        var result = CappedSuccess(
            SourceQueryActions.Callers,
            target,
            handle.BuildKey,
            resolvedTarget,
            lines,
            limit,
            "Narrow with namespace_filter, lower depth, or target a specific overload ID.",
            () => FormatBreakdown(ordered.Select(x => x.Namespace), ordered.Select(x => x.EdgeKind)));

        var usedAncestors = ordered
            .Take(limit)
            .Select(x => x.ViaBaseFull)
            .Where(x => !string.IsNullOrEmpty(x))
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (usedAncestors.Count > 0)
        {
            var polyHint = $"Includes polymorphic callers via overridden base method(s): {string.Join(", ", usedAncestors)}.";
            var combinedHint = string.IsNullOrEmpty(result.Hint) ? polyHint : $"{result.Hint} {polyHint}";
            result = result with { Hint = combinedHint };
        }

        return result;
    }

    private static SourceQueryResult ExecuteCallees(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int depth,
        int limit)
    {
        var resolved = ResolveMembers(
            conns, handle, SourceQueryActions.Callees, target, nsFilter,
            allowMultipleOverloadsOnSameType: false, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var resolvedTarget = string.Join(",", resolved.Members.Select(m => m.Id));
        var seedIds = resolved.Members.Select(m => m.Id).ToList();
        var ordered = TraverseCallGraph(
            conns, seedIds, ancestorLabels: null, incoming: false, depth, nsFilter);
        var results = ordered.Select(x => x.Line).ToList();

        return CappedSuccess(
            SourceQueryActions.Callees,
            target,
            handle.BuildKey,
            resolvedTarget,
            results,
            limit,
            "Narrow with namespace_filter or lower depth.",
            () => FormatBreakdown(ordered.Select(x => x.Namespace), ordered.Select(x => x.EdgeKind)));
    }

    private static SourceQueryResult ExecuteRefs(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? rawKind,
        string? nsFilter,
        int limit)
    {
        var refKind = rawKind?.Trim().ToLowerInvariant();
        string[] edgeKinds = refKind switch
        {
            null or "" or "all" => [EdgeKinds.FieldRead, EdgeKinds.FieldWrite, EdgeKinds.TypeRef],
            "read" or EdgeKinds.FieldRead => [EdgeKinds.FieldRead],
            "write" or EdgeKinds.FieldWrite => [EdgeKinds.FieldWrite],
            "type" or EdgeKinds.TypeRef => [EdgeKinds.TypeRef],
            _ => []
        };

        if (edgeKinds.Length == 0)
        {
            return ErrorResult(
                SourceQueryActions.Refs,
                target,
                handle.BuildKey,
                "Invalid refs kind. Expected: read, write, type_ref, or all.");
        }

        var targetIds = new List<string>();
        var isTypeTarget = false;

        if (!target.StartsWith("T:", StringComparison.OrdinalIgnoreCase))
        {
            var memberRes = ResolveMembers(
                conns, handle, SourceQueryActions.Refs, target, nsFilter: null,
                allowMultipleOverloadsOnSameType: true, limit);
            if (memberRes.ErrorOrAmbiguous is { Ambiguous: true })
                return memberRes.ErrorOrAmbiguous;

            if (memberRes.Members.Count > 0)
                targetIds.AddRange(memberRes.Members.Select(m => m.Id));
        }

        if (targetIds.Count == 0)
        {
            var typeRes = ResolveTypes(conns, handle, SourceQueryActions.Refs, target, nsFilter: null, limit);
            if (typeRes.ErrorOrAmbiguous is not null)
                return typeRes.ErrorOrAmbiguous;

            targetIds.Add(typeRes.Types[0].Id);
            isTypeTarget = true;
        }

        var edges = QueryEdgesByTarget(conns, targetIds, edgeKinds);
        var sourceIds = edges.Select(e => e.SourceId).Distinct(StringComparer.Ordinal).ToList();
        var memberMap = LoadMembersByIds(conns, sourceIds);
        var typeMap = LoadTypesByIds(conns, sourceIds);

        var items = new List<(string SortKey, string Line, string Namespace, string Kind)>();

        foreach (var edge in edges)
        {
            if (!TryDescribeSymbol(edge.SourceId, memberMap, typeMap, out var ns, out var display, out var loc))
                continue;

            if (!MatchesNamespace(ns, nsFilter))
                continue;

            var viaSuffix = !string.IsNullOrEmpty(edge.ViaCompilerGenerated)
                ? $" via {edge.ViaCompilerGenerated}"
                : string.Empty;
            var line = $"{edge.Kind} | {display}{viaSuffix} — {loc}";
            items.Add(($"{edge.Kind}|{display}", line, ns ?? string.Empty, edge.Kind));
        }

        if (isTypeTarget && (refKind is null or "" or "all" or "type" or EdgeKinds.TypeRef))
        {
            var attrTargets = QueryAttributeUsages(conns, targetIds[0]);
            var attrIds = attrTargets.Select(a => a.TargetId).Distinct(StringComparer.Ordinal).ToList();
            var attrMembers = LoadMembersByIds(conns, attrIds);
            var attrTypes = LoadTypesByIds(conns, attrIds);

            foreach (var attr in attrTargets)
            {
                if (!TryDescribeSymbol(attr.TargetId, attrMembers, attrTypes, out var ns, out var display, out var loc))
                    continue;

                if (!MatchesNamespace(ns, nsFilter))
                    continue;

                var line = $"attribute | {display} — {loc}";
                items.Add(($"attribute|{display}", line, ns ?? string.Empty, "attribute"));
            }
        }

        var deduped = items
            .OrderBy(i => i.SortKey, StringComparer.OrdinalIgnoreCase)
            .GroupBy(i => i.Line, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
        var ordered = deduped.Select(i => i.Line).ToList();

        return CappedSuccess(
            SourceQueryActions.Refs,
            target,
            handle.BuildKey,
            string.Join(",", targetIds),
            ordered,
            limit,
            "Narrow with kind ('read', 'write', 'type_ref') or namespace_filter.",
            () => FormatBreakdown(deduped.Select(i => i.Namespace), deduped.Select(i => i.Kind)));
    }

    private static SourceQueryResult ExecuteOverrides(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int limit)
    {
        var resolved = ResolveMembers(
            conns, handle, SourceQueryActions.Overrides, target, nsFilter: null,
            allowMultipleOverloadsOnSameType: true, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var frontier = resolved.Members.Select(m => m.Id).ToList();
        var visited = new HashSet<string>(frontier, StringComparer.Ordinal);
        var discovered = new List<(string SourceId, string Kind)>();

        while (frontier.Count > 0)
        {
            var edges = QueryEdgesByTarget(conns, frontier, OverrideEdgeKinds);
            var nextFrontier = new List<string>();
            foreach (var edge in edges)
            {
                if (visited.Add(edge.SourceId))
                {
                    discovered.Add((edge.SourceId, edge.Kind));
                    nextFrontier.Add(edge.SourceId);
                }
            }
            frontier = nextFrontier;
        }

        var memberMap = LoadMembersByIds(conns, discovered.Select(d => d.SourceId).Distinct(StringComparer.Ordinal).ToList());
        var items = new List<(string SortKey, string Line, string Namespace, string Kind)>();

        foreach (var (sourceId, edgeKind) in discovered)
        {
            if (!memberMap.TryGetValue(sourceId, out var m))
                continue;
            if (!MatchesNamespace(m.DeclaringNamespace, nsFilter))
                continue;

            var display = $"{m.DeclaringFullName}.{m.Signature}";
            var loc = FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            items.Add((display, $"{edgeKind} | {display} — {loc}", m.DeclaringNamespace, edgeKind));
        }

        var sorted = items
            .OrderBy(i => i.SortKey, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var ordered = sorted.Select(i => i.Line).ToList();

        return CappedSuccess(
            SourceQueryActions.Overrides,
            target,
            handle.BuildKey,
            string.Join(",", resolved.Members.Select(m => m.Id)),
            ordered,
            limit,
            "Narrow with namespace_filter or target a specific overload.",
            () => FormatBreakdown(sorted.Select(i => i.Namespace), sorted.Select(i => i.Kind)));
    }

    private static SourceQueryResult ExecuteSubtypes(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? rawKind,
        string? nsFilter,
        int limit)
    {
        var kindFilter = string.IsNullOrWhiteSpace(rawKind) ? null : rawKind.Trim().ToLowerInvariant();
        if (kindFilter is not null &&
            kindFilter is not (TypeKinds.Class or TypeKinds.Struct or TypeKinds.Interface or TypeKinds.Enum or TypeKinds.Delegate))
        {
            return ErrorResult(
                SourceQueryActions.Subtypes,
                target,
                handle.BuildKey,
                $"Invalid kind '{rawKind}'. Expected class, struct, interface, enum, or delegate.");
        }

        var resolved = ResolveTypes(conns, handle, SourceQueryActions.Subtypes, target, nsFilter: null, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var root = resolved.Types[0];
        var visited = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        var frontier = new List<string> { root.Id };
        var subtypes = new List<TypeInfo>();

        while (frontier.Count > 0)
        {
            var direct = QueryDirectSubtypes(conns, frontier);
            var nextFrontier = new List<string>();
            foreach (var t in direct)
            {
                if (visited.Add(t.Id))
                {
                    subtypes.Add(t);
                    nextFrontier.Add(t.Id);
                }
            }
            frontier = nextFrontier;
        }

        var filtered = subtypes
            .Where(t => MatchesNamespace(t.Namespace, nsFilter))
            .Where(t => kindFilter is null || t.Kind.Equals(kindFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ordered = filtered
            .Select(t =>
            {
                var baseSuffix = t.BaseTypeId is not null ? $" : {SymbolId.ShortTypeName(t.BaseTypeId)}" : string.Empty;
                var loc = FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
                return $"{t.Kind} | {t.FullName}{baseSuffix} — {loc}";
            })
            .ToList();

        return CappedSuccess(
            SourceQueryActions.Subtypes,
            target,
            handle.BuildKey,
            root.Id,
            ordered,
            limit,
            "Narrow with namespace_filter or kind.",
            () => FormatBreakdown(
                filtered.Select(t => t.Namespace),
                filtered.Select(t => t.Kind),
                filtered.Select(t => t.BaseTypeId).Where(b => b is not null)!));
    }

    private static SourceQueryResult ExecuteSource(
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
            var typeRes = ResolveTypes(conns, handle, SourceQueryActions.Source, target, nsFilter, limit);
            if (typeRes.ErrorOrAmbiguous is not null)
            {
                if (typeRes.ErrorOrAmbiguous.Ambiguous)
                    return typeRes.ErrorOrAmbiguous;

                var memRes = ResolveMembers(
                    conns, handle, SourceQueryActions.Source, target, nsFilter,
                    allowMultipleOverloadsOnSameType: false, limit);
                if (memRes.ErrorOrAmbiguous is not null)
                    return memRes.ErrorOrAmbiguous;

                var declaringTypes = LoadTypesByIds(conns, [memRes.Members[0].TypeId]);
                if (!declaringTypes.TryGetValue(memRes.Members[0].TypeId, out typeTarget))
                    return ErrorResult(SourceQueryActions.Source, target, handle.BuildKey, $"Declaring type for '{target}' not found.");
            }
            else
            {
                typeTarget = typeRes.Types[0];
            }
        }
        else
        {
            var memRes = ResolveMembers(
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
                var typeRes = ResolveTypes(conns, handle, SourceQueryActions.Source, target, nsFilter, limit);
                if (typeRes.ErrorOrAmbiguous is not null)
                    return typeRes.ErrorOrAmbiguous;

                typeTarget = typeRes.Types[0];
                if (request.StartLine is null)
                {
                    return ErrorResult(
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
        var topLevelTypeId = FindTopLevelTypeId(conns, startingTypeId);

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
                var refreshed = LoadMembersByIds(conns, [memberTarget.Id]);
                if (refreshed.TryGetValue(memberTarget.Id, out var updated))
                {
                    sourceFile = updated.SourceFile;
                    rowStartLine = updated.StartLine;
                    rowEndLine = updated.EndLine;
                }
            }
            else if (typeTarget is not null)
            {
                var refreshed = LoadTypesByIds(conns, [typeTarget.Id]);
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
            return ErrorResult(
                SourceQueryActions.Source,
                target,
                handle.BuildKey,
                $"Decompiled source for '{resolvedName}' is not available on disk.",
                resolvedTarget: targetId);
        }

        var allLines = File.ReadAllLines(diskPath);
        if (allLines.Length == 0)
        {
            return ErrorResult(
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
            var requestedEnd = request.EndLine ?? Math.Min(effectiveStart + DefaultMemberSourceMaxLines - 1, allLines.Length);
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
            var maxLines = request.WholeType ? DefaultWholeTypeSourceMaxLines : DefaultMemberSourceMaxLines;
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

    private static List<string> ExpandAccessorSeedIds(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<MemberInfo> resolvedMembers)
    {
        var seedSet = new HashSet<string>(resolvedMembers.Select(m => m.Id), StringComparer.Ordinal);
        var accessorTargets = resolvedMembers
            .Where(m => m.Kind is MemberKinds.Property or MemberKinds.Event)
            .GroupBy(m => m.TypeId, StringComparer.Ordinal);

        foreach (var group in accessorTargets)
        {
            var typeMembers = QueryTypeMembers(conns, group.Key);
            foreach (var target in group)
            {
                foreach (var tm in typeMembers)
                {
                    if (tm.Kind != MemberKinds.Method)
                        continue;

                    var isAccessor = target.Kind == MemberKinds.Property
                        ? tm.Name == $"get_{target.Name}" || tm.Name == $"set_{target.Name}"
                        : tm.Name == $"add_{target.Name}" || tm.Name == $"remove_{target.Name}";

                    if (isAccessor)
                        seedSet.Add(tm.Id);
                }
            }
        }

        return seedSet.ToList();
    }

    private static Dictionary<string, (string ShortLabel, string FullLabel)> DiscoverOverrideAncestors(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> directSeedIds)
    {
        var visited = new HashSet<string>(directSeedIds, StringComparer.Ordinal);
        var frontier = new List<string>(directSeedIds);
        var ancestorIds = new List<string>();

        while (frontier.Count > 0)
        {
            var edges = QueryEdgesBySource(conns, frontier, OverrideEdgeKinds);
            var nextFrontier = new List<string>();
            foreach (var edge in edges)
            {
                if (visited.Add(edge.TargetId))
                {
                    ancestorIds.Add(edge.TargetId);
                    nextFrontier.Add(edge.TargetId);
                }
            }
            frontier = nextFrontier;
        }

        var result = new Dictionary<string, (string ShortLabel, string FullLabel)>(StringComparer.Ordinal);
        if (ancestorIds.Count == 0)
            return result;

        var ancestorMembers = LoadMembersByIds(conns, ancestorIds);
        foreach (var ancestorId in ancestorIds)
        {
            if (ancestorMembers.TryGetValue(ancestorId, out var am))
            {
                result[ancestorId] = ($"{StripArity(am.DeclaringName)}.{am.Name}", $"{am.DeclaringFullName}.{am.Name}");
            }
            else
            {
                var body = SymbolId.StripPrefix(ancestorId);
                var paren = body.IndexOf('(');
                if (paren >= 0)
                    body = body[..paren];

                var lastDot = body.LastIndexOf('.');
                var prevDot = lastDot > 0 ? body.LastIndexOf('.', lastDot - 1) : -1;
                var shortLabel = prevDot >= 0 ? body[(prevDot + 1)..] : body;
                result[ancestorId] = (shortLabel, body);
            }
        }

        return result;
    }

    private static List<(string Line, string Namespace, string EdgeKind, string? ViaBaseFull)> TraverseCallGraph(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> directSeedIds,
        IReadOnlyDictionary<string, (string ShortLabel, string FullLabel)>? ancestorLabels,
        bool incoming,
        int depth,
        string? nsFilter)
    {
        var directSeedSet = new HashSet<string>(directSeedIds, StringComparer.Ordinal);
        var frontier = new List<string>(directSeedIds);
        if (ancestorLabels is not null)
            frontier.AddRange(ancestorLabels.Keys);

        var expanded = new HashSet<string>(StringComparer.Ordinal);
        var seenEdges = new HashSet<(string NodeId, string Kind, string Via)>();
        var directHop1Nodes = new HashSet<string>(StringComparer.Ordinal);
        var rawHits = new List<(int Hop, string NodeId, string EdgeKind, string? Via, string? ViaBaseFull)>();

        for (var hop = 1; hop <= depth && frontier.Count > 0; hop++)
        {
            var edges = incoming
                ? QueryEdgesByTarget(conns, frontier, CallEdgeKinds)
                : QueryEdgesBySource(conns, frontier, CallEdgeKinds);

            IEnumerable<EdgeRow> orderedEdges = hop == 1 && incoming && ancestorLabels is { Count: > 0 }
                ? edges.OrderBy(e => directSeedSet.Contains(e.TargetId) ? 0 : 1)
                : edges;

            var nextFrontier = new List<string>();
            foreach (var edge in orderedEdges)
            {
                var nodeId = incoming ? edge.SourceId : edge.TargetId;
                var via = edge.ViaCompilerGenerated ?? string.Empty;

                string? viaBaseFull = null;
                if (hop == 1 && incoming && !directSeedSet.Contains(edge.TargetId))
                {
                    // Non-virtual 'call' to an overridden base method (e.g. sibling base.Method()) cannot dispatch polymorphically to this override.
                    if (edge.Kind == EdgeKinds.Call || directHop1Nodes.Contains(nodeId))
                        continue;

                    if (ancestorLabels is not null && ancestorLabels.TryGetValue(edge.TargetId, out var anc))
                        viaBaseFull = anc.FullLabel;
                }
                else if (hop == 1 && incoming)
                {
                    directHop1Nodes.Add(nodeId);
                }

                if (seenEdges.Add((nodeId, edge.Kind, via)))
                    rawHits.Add((hop, nodeId, edge.Kind, edge.ViaCompilerGenerated, viaBaseFull));

                if (expanded.Add(nodeId))
                    nextFrontier.Add(nodeId);
            }

            frontier = nextFrontier;
        }

        var nodeIds = rawHits.Select(h => h.NodeId).Distinct(StringComparer.Ordinal).ToList();
        var memberMap = LoadMembersByIds(conns, nodeIds);
        var typeMap = LoadTypesByIds(conns, nodeIds);

        var formatted = new List<(int Hop, string Display, string Line, string Namespace, string EdgeKind, string? ViaBaseFull)>();
        foreach (var (hop, nodeId, edgeKind, via, viaBaseFull) in rawHits)
        {
            string? ns;
            string display;
            string loc;

            if (memberMap.TryGetValue(nodeId, out var m))
            {
                ns = m.DeclaringNamespace;
                display = $"{m.DeclaringFullName}.{m.Signature}";
                loc = FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            }
            else if (typeMap.TryGetValue(nodeId, out var t))
            {
                ns = t.Namespace;
                display = t.FullName;
                loc = FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
            }
            else
            {
                ns = InferNamespaceFromId(nodeId);
                display = SymbolId.StripPrefix(nodeId);
                loc = "external";
            }

            if (!MatchesNamespace(ns, nsFilter))
                continue;

            var prefix = depth > 1 ? $"[d{hop}] " : string.Empty;
            var isViaBase = !string.IsNullOrEmpty(viaBaseFull);
            var viaSuffix = (isViaBase, via) switch
            {
                (true, { Length: > 0 }) => $" via base, {via}",
                (true, _) => " via base",
                (false, { Length: > 0 }) => $" via {via}",
                _ => string.Empty
            };
            var line = $"{prefix}{display} ({edgeKind}{viaSuffix}) — {loc}";
            formatted.Add((hop, display, line, ns ?? string.Empty, edgeKind, viaBaseFull));
        }

        return formatted
            .OrderBy(f => f.Hop)
            .ThenBy(f => f.Display, StringComparer.OrdinalIgnoreCase)
            .Select(f => (f.Line, f.Namespace, f.EdgeKind, f.ViaBaseFull))
            .ToList();
    }

    private static TypeResolution ResolveTypes(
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
                ReadTypesInto(cmd, seen, results);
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
                ReadTypesInto(cmd, seen, results, nsFilter);
            }
        }

        if (results.Count == 0)
        {
            var includeArity = !target.Contains('`', StringComparison.Ordinal);
            var arityPattern = EscapeLike(target) + "`%";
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
                ReadTypesInto(cmd, seen, results, nsFilter);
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
                .Select(t => $"{t.Kind} | {t.FullName} — {FormatLocation(t.SourceFile, t.StartLine, t.Assembly)}")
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

    private static MemberResolution ResolveMembers(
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
                ReadMembersInto(cmd, seen, matches);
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
                ReadMembersInto(cmd, seen, matches);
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
                    ReadMembersInto(cmd, seen, matches);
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
                ReadMembersInto(cmd, seen, matches, nsFilter);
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
                .Select(m => $"{m.DeclaringFullName}.{m.Signature} — {FormatLocation(m.SourceFile, m.StartLine, m.Assembly)}")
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
                .Select(m => $"{m.DeclaringFullName}.{m.Signature} [{m.Id}] — {FormatLocation(m.SourceFile, m.StartLine, m.Assembly)}")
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

    private static List<string> QueryTypeInterfaces(IReadOnlyList<SqliteConnection> conns, string typeId)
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

    private static List<string> QueryTargetAttributes(IReadOnlyList<SqliteConnection> conns, string targetId)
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

    private static List<MemberInfo> QueryTypeMembers(IReadOnlyList<SqliteConnection> conns, string typeId)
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

    private const int MaxSqliteInParameters = 500;

    private static List<TypeInfo> QueryDirectSubtypes(IReadOnlyList<SqliteConnection> conns, IReadOnlyList<string> typeIds)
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

    private static List<EdgeRow> QueryEdgesByTarget(
        IReadOnlyList<SqliteConnection> conns,
        IReadOnlyList<string> targetIds,
        IReadOnlyList<string> kinds) =>
        QueryEdges(conns, "target_id", targetIds, kinds);

    private static List<EdgeRow> QueryEdgesBySource(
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

    private static List<AttributeRow> QueryAttributeUsages(IReadOnlyList<SqliteConnection> conns, string attributeTypeId)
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

    private static Dictionary<string, MemberInfo> LoadMembersByIds(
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

    private static Dictionary<string, TypeInfo> LoadTypesByIds(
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

    private static string FindTopLevelTypeId(IReadOnlyList<SqliteConnection> conns, string typeId)
    {
        var current = typeId;
        var visited = new HashSet<string>(StringComparer.Ordinal);

        while (visited.Add(current))
        {
            var map = LoadTypesByIds(conns, [current]);
            if (!map.TryGetValue(current, out var info) || string.IsNullOrEmpty(info.DeclaringTypeId))
                return current;
            current = info.DeclaringTypeId;
        }

        return current;
    }

    private static bool TryDescribeSymbol(
        string id,
        IReadOnlyDictionary<string, MemberInfo> memberMap,
        IReadOnlyDictionary<string, TypeInfo> typeMap,
        out string? ns,
        out string display,
        out string loc)
    {
        if (memberMap.TryGetValue(id, out var m))
        {
            ns = m.DeclaringNamespace;
            display = $"{m.DeclaringFullName}.{m.Signature}";
            loc = FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            return true;
        }

        if (typeMap.TryGetValue(id, out var t))
        {
            ns = t.Namespace;
            display = t.FullName;
            loc = FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
            return true;
        }

        ns = null;
        display = string.Empty;
        loc = string.Empty;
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
        var loc = FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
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

    private static bool MatchesNamespace(string? ns, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return true;
        if (string.IsNullOrEmpty(ns))
            return false;

        return ns.Equals(filter, StringComparison.OrdinalIgnoreCase) ||
               ns.StartsWith(filter + ".", StringComparison.OrdinalIgnoreCase);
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

    private static string StripArity(string name)
    {
        var tick = name.LastIndexOf('`');
        if (tick > 0 && tick < name.Length - 1 && name[(tick + 1)..].All(char.IsDigit))
            return name[..tick];
        return name;
    }

    private static string? InferNamespaceFromId(string id)
    {
        var body = SymbolId.StripPrefix(id);
        var paren = body.IndexOf('(');
        if (paren >= 0)
            body = body[..paren];
        var lastDot = body.LastIndexOf('.');
        return lastDot > 0 ? body[..lastDot] : null;
    }

    private static string FormatLocation(string? sourceFile, int? startLine, string assembly)
    {
        if (!string.IsNullOrWhiteSpace(sourceFile))
        {
            const string defaultPrefix = "Assembly-CSharp/";
            var displayFile = sourceFile.StartsWith(defaultPrefix, StringComparison.Ordinal)
                ? sourceFile[defaultPrefix.Length..]
                : sourceFile;

            return startLine is > 0
                ? $"{displayFile}:{startLine.Value.ToString(CultureInfo.InvariantCulture)}"
                : displayFile;
        }
        return assembly;
    }

    private static string? ResolveDiskPath(string sourceDir, string? sourceFile)
    {
        if (string.IsNullOrWhiteSpace(sourceFile))
            return null;
        return Path.IsPathRooted(sourceFile)
            ? sourceFile
            : Path.Combine(sourceDir, sourceFile);
    }

    private static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal)
             .Replace("%", @"\%", StringComparison.Ordinal)
             .Replace("_", @"\_", StringComparison.Ordinal);

    private static string BuildInClause(string prefix, int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(i => $"{prefix}{i}"));

    private static void AddInParameters(SqliteCommand cmd, string prefix, IReadOnlyList<string> values) =>
        AddInParameters(cmd, prefix, values, 0, values.Count);

    private static void AddInParameters(SqliteCommand cmd, string prefix, IReadOnlyList<string> values, int offset, int count)
    {
        for (var i = 0; i < count; i++)
            cmd.Parameters.AddWithValue($"{prefix}{i}", values[offset + i]);
    }

    private static void ReadTypesInto(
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
            if (!MatchesNamespace(row.Namespace, nsFilter))
                continue;
            targetList.Add(row);
        }
    }

    private static void ReadMembersInto(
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
            if (!MatchesNamespace(row.DeclaringNamespace, nsFilter))
                continue;
            targetList.Add(row);
        }
    }

    private static TypeInfo ReadTypeInfo(SqliteDataReader r) =>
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

    private static MemberInfo ReadMemberInfo(SqliteDataReader r) =>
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

    private static SourceQueryResult CappedSuccess(
        string action,
        string query,
        string buildKey,
        string? resolvedTarget,
        IReadOnlyList<string> allResults,
        int limit,
        string narrowingHint,
        Func<string?>? buildBreakdown = null)
    {
        var total = allResults.Count;
        var capped = total <= limit ? allResults : allResults.Take(limit).ToList();
        var leftOut = Math.Max(0, total - capped.Count);
        var hint = leftOut > 0
            ? $"Showing {capped.Count} of {total} results ({leftOut} omitted). {narrowingHint}"
            : null;
        var breakdown = leftOut > 0 ? buildBreakdown?.Invoke() : null;

        return new SourceQueryResult(
            Ok: true,
            Action: action,
            Query: query,
            BuildKey: buildKey,
            ResolvedTarget: resolvedTarget,
            Results: capped,
            Total: total,
            LeftOut: leftOut,
            Hint: hint,
            Breakdown: breakdown);
    }

    private static string FormatBreakdown(
        IEnumerable<string> namespaces,
        IEnumerable<string>? kinds = null,
        IEnumerable<string>? baseTypes = null)
    {
        var sb = new StringBuilder();

        var nsGroups = namespaces
            .Select(ns => string.IsNullOrWhiteSpace(ns) ? "_Global" : ns)
            .GroupBy(ns => ns, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Count: g.Count()))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var topNs = nsGroups.Take(6).ToList();
        sb.Append(string.Join(", ", topNs.Select(g => $"{g.Name}: {g.Count.ToString(CultureInfo.InvariantCulture)}")));
        if (nsGroups.Count > 6)
        {
            var otherCount = nsGroups.Skip(6).Sum(g => g.Count);
            sb.Append(", other: ").Append(otherCount.ToString(CultureInfo.InvariantCulture));
        }

        if (kinds is not null)
        {
            var kindGroups = kinds
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.Key, Count: g.Count()))
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (kindGroups.Count > 1)
            {
                sb.Append(" | kinds: ")
                  .Append(string.Join(", ", kindGroups.Select(g => $"{g.Name}: {g.Count.ToString(CultureInfo.InvariantCulture)}")));
            }
        }

        if (baseTypes is not null)
        {
            var baseGroups = baseTypes
                .Where(b => !string.IsNullOrWhiteSpace(b))
                .Select(SymbolId.StripPrefix)
                .Where(b => b is not ("System.Object" or "Object" or "System.ValueType" or "ValueType"))
                .Select(SymbolId.ShortTypeName)
                .Where(b => !string.IsNullOrWhiteSpace(b) && b is not ("Object" or "ValueType"))
                .GroupBy(b => b, StringComparer.Ordinal)
                .Select(g => (Name: g.Key, Count: g.Count()))
                .Where(g => g.Count >= 2)
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .ToList();

            if (baseGroups.Count > 0)
            {
                sb.Append(" | bases: ")
                  .Append(string.Join(", ", baseGroups.Select(g => $"{g.Name}: {g.Count.ToString(CultureInfo.InvariantCulture)}")));
            }
        }

        return sb.ToString();
    }

    private static SourceQueryResult ErrorResult(
        string action,
        string query,
        string buildKey,
        string error,
        string? resolvedTarget = null) =>
        new(
            Ok: false,
            Action: action,
            Query: query,
            BuildKey: buildKey,
            ResolvedTarget: resolvedTarget,
            Results: [],
            Total: 0,
            LeftOut: 0,
            Hint: null,
            Error: error);

    private sealed record TypeInfo(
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

    private sealed record MemberInfo(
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

    private sealed record TypeResolution(IReadOnlyList<TypeInfo> Types, SourceQueryResult? ErrorOrAmbiguous);
    private sealed record MemberResolution(IReadOnlyList<MemberInfo> Members, SourceQueryResult? ErrorOrAmbiguous);
}
