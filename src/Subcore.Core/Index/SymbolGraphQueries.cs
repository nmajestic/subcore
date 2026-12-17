using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

internal static class SymbolGraphQueries
{
    private static readonly string[] CallEdgeKinds = [EdgeKinds.Call, EdgeKinds.CallVirt, EdgeKinds.Delegate];
    private static readonly string[] OverrideEdgeKinds = [EdgeKinds.Override, EdgeKinds.Implements];

    internal static SourceQueryResult ExecuteCallers(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int depth,
        int limit)
    {
        var resolved = SymbolResolver.ResolveMembers(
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
        var result = SymbolQueryFormatting.CappedSuccess(
            SourceQueryActions.Callers,
            target,
            handle.BuildKey,
            resolvedTarget,
            lines,
            limit,
            "Narrow with namespace_filter, lower depth, or target a specific overload ID.",
            () => SymbolQueryFormatting.FormatBreakdown(ordered.Select(x => x.Namespace), ordered.Select(x => x.EdgeKind)));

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

    internal static SourceQueryResult ExecuteCallees(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int depth,
        int limit)
    {
        var resolved = SymbolResolver.ResolveMembers(
            conns, handle, SourceQueryActions.Callees, target, nsFilter,
            allowMultipleOverloadsOnSameType: false, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var resolvedTarget = string.Join(",", resolved.Members.Select(m => m.Id));
        var seedIds = resolved.Members.Select(m => m.Id).ToList();
        var ordered = TraverseCallGraph(
            conns, seedIds, ancestorLabels: null, incoming: false, depth, nsFilter);
        var results = ordered.Select(x => x.Line).ToList();

        return SymbolQueryFormatting.CappedSuccess(
            SourceQueryActions.Callees,
            target,
            handle.BuildKey,
            resolvedTarget,
            results,
            limit,
            "Narrow with namespace_filter or lower depth.",
            () => SymbolQueryFormatting.FormatBreakdown(ordered.Select(x => x.Namespace), ordered.Select(x => x.EdgeKind)));
    }

    internal static SourceQueryResult ExecuteRefs(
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
            return SymbolQueryFormatting.ErrorResult(
                SourceQueryActions.Refs,
                target,
                handle.BuildKey,
                "Invalid refs kind. Expected: read, write, type_ref, or all.");
        }

        var targetIds = new List<string>();
        var isTypeTarget = false;

        if (!target.StartsWith("T:", StringComparison.OrdinalIgnoreCase))
        {
            var memberRes = SymbolResolver.ResolveMembers(
                conns, handle, SourceQueryActions.Refs, target, nsFilter: null,
                allowMultipleOverloadsOnSameType: true, limit);
            if (memberRes.ErrorOrAmbiguous is { Ambiguous: true })
                return memberRes.ErrorOrAmbiguous;

            if (memberRes.Members.Count > 0)
                targetIds.AddRange(memberRes.Members.Select(m => m.Id));
        }

        if (targetIds.Count == 0)
        {
            var typeRes = SymbolResolver.ResolveTypes(conns, handle, SourceQueryActions.Refs, target, nsFilter: null, limit);
            if (typeRes.ErrorOrAmbiguous is not null)
                return typeRes.ErrorOrAmbiguous;

            targetIds.Add(typeRes.Types[0].Id);
            isTypeTarget = true;
        }

        var edges = SymbolQueryStore.QueryEdgesByTarget(conns, targetIds, edgeKinds);
        var sourceIds = edges.Select(e => e.SourceId).Distinct(StringComparer.Ordinal).ToList();
        var memberMap = SymbolQueryStore.LoadMembersByIds(conns, sourceIds);
        var typeMap = SymbolQueryStore.LoadTypesByIds(conns, sourceIds);

        var items = new List<(string SortKey, string Line, string Namespace, string Kind)>();

        foreach (var edge in edges)
        {
            if (!TryDescribeSymbol(edge.SourceId, memberMap, typeMap, out var ns, out var display, out var loc))
                continue;

            if (!SymbolQueryFormatting.MatchesNamespace(ns, nsFilter))
                continue;

            var viaSuffix = !string.IsNullOrEmpty(edge.ViaCompilerGenerated)
                ? $" via {edge.ViaCompilerGenerated}"
                : string.Empty;
            var line = $"{edge.Kind} | {display}{viaSuffix} — {loc}";
            items.Add(($"{edge.Kind}|{display}", line, ns ?? string.Empty, edge.Kind));
        }

        if (isTypeTarget && (refKind is null or "" or "all" or "type" or EdgeKinds.TypeRef))
        {
            var attrTargets = SymbolQueryStore.QueryAttributeUsages(conns, targetIds[0]);
            var attrIds = attrTargets.Select(a => a.TargetId).Distinct(StringComparer.Ordinal).ToList();
            var attrMembers = SymbolQueryStore.LoadMembersByIds(conns, attrIds);
            var attrTypes = SymbolQueryStore.LoadTypesByIds(conns, attrIds);

            foreach (var attr in attrTargets)
            {
                if (!TryDescribeSymbol(attr.TargetId, attrMembers, attrTypes, out var ns, out var display, out var loc))
                    continue;

                if (!SymbolQueryFormatting.MatchesNamespace(ns, nsFilter))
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

        return SymbolQueryFormatting.CappedSuccess(
            SourceQueryActions.Refs,
            target,
            handle.BuildKey,
            string.Join(",", targetIds),
            ordered,
            limit,
            "Narrow with kind ('read', 'write', 'type_ref') or namespace_filter.",
            () => SymbolQueryFormatting.FormatBreakdown(deduped.Select(i => i.Namespace), deduped.Select(i => i.Kind)));
    }

    internal static SourceQueryResult ExecuteOverrides(
        IReadOnlyList<SqliteConnection> conns,
        SourceIndexHandle handle,
        string target,
        string? nsFilter,
        int limit)
    {
        var resolved = SymbolResolver.ResolveMembers(
            conns, handle, SourceQueryActions.Overrides, target, nsFilter: null,
            allowMultipleOverloadsOnSameType: true, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var frontier = resolved.Members.Select(m => m.Id).ToList();
        var visited = new HashSet<string>(frontier, StringComparer.Ordinal);
        var discovered = new List<(string SourceId, string Kind)>();

        while (frontier.Count > 0)
        {
            var edges = SymbolQueryStore.QueryEdgesByTarget(conns, frontier, OverrideEdgeKinds);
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

        var memberMap = SymbolQueryStore.LoadMembersByIds(conns, discovered.Select(d => d.SourceId).Distinct(StringComparer.Ordinal).ToList());
        var items = new List<(string SortKey, string Line, string Namespace, string Kind)>();

        foreach (var (sourceId, edgeKind) in discovered)
        {
            if (!memberMap.TryGetValue(sourceId, out var m))
                continue;
            if (!SymbolQueryFormatting.MatchesNamespace(m.DeclaringNamespace, nsFilter))
                continue;

            var display = $"{m.DeclaringFullName}.{m.Signature}";
            var loc = SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            items.Add((display, $"{edgeKind} | {display} — {loc}", m.DeclaringNamespace, edgeKind));
        }

        var sorted = items
            .OrderBy(i => i.SortKey, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var ordered = sorted.Select(i => i.Line).ToList();

        return SymbolQueryFormatting.CappedSuccess(
            SourceQueryActions.Overrides,
            target,
            handle.BuildKey,
            string.Join(",", resolved.Members.Select(m => m.Id)),
            ordered,
            limit,
            "Narrow with namespace_filter or target a specific overload.",
            () => SymbolQueryFormatting.FormatBreakdown(sorted.Select(i => i.Namespace), sorted.Select(i => i.Kind)));
    }

    internal static SourceQueryResult ExecuteSubtypes(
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
            return SymbolQueryFormatting.ErrorResult(
                SourceQueryActions.Subtypes,
                target,
                handle.BuildKey,
                $"Invalid kind '{rawKind}'. Expected class, struct, interface, enum, or delegate.");
        }

        var resolved = SymbolResolver.ResolveTypes(conns, handle, SourceQueryActions.Subtypes, target, nsFilter: null, limit);
        if (resolved.ErrorOrAmbiguous is not null)
            return resolved.ErrorOrAmbiguous;

        var root = resolved.Types[0];
        var visited = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        var frontier = new List<string> { root.Id };
        var subtypes = new List<TypeInfo>();

        while (frontier.Count > 0)
        {
            var direct = SymbolQueryStore.QueryDirectSubtypes(conns, frontier);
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
            .Where(t => SymbolQueryFormatting.MatchesNamespace(t.Namespace, nsFilter))
            .Where(t => kindFilter is null || t.Kind.Equals(kindFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ordered = filtered
            .Select(t =>
            {
                var baseSuffix = t.BaseTypeId is not null ? $" : {SymbolId.ShortTypeName(t.BaseTypeId)}" : string.Empty;
                var loc = SymbolQueryFormatting.FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
                return $"{t.Kind} | {t.FullName}{baseSuffix} — {loc}";
            })
            .ToList();

        return SymbolQueryFormatting.CappedSuccess(
            SourceQueryActions.Subtypes,
            target,
            handle.BuildKey,
            root.Id,
            ordered,
            limit,
            "Narrow with namespace_filter or kind.",
            () => SymbolQueryFormatting.FormatBreakdown(
                filtered.Select(t => t.Namespace),
                filtered.Select(t => t.Kind),
                filtered.Select(t => t.BaseTypeId).Where(b => b is not null)!));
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
            var typeMembers = SymbolQueryStore.QueryTypeMembers(conns, group.Key);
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
            var edges = SymbolQueryStore.QueryEdgesBySource(conns, frontier, OverrideEdgeKinds);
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

        var ancestorMembers = SymbolQueryStore.LoadMembersByIds(conns, ancestorIds);
        foreach (var ancestorId in ancestorIds)
        {
            if (ancestorMembers.TryGetValue(ancestorId, out var am))
            {
                result[ancestorId] = ($"{SymbolResolver.StripArity(am.DeclaringName)}.{am.Name}", $"{am.DeclaringFullName}.{am.Name}");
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
                ? SymbolQueryStore.QueryEdgesByTarget(conns, frontier, CallEdgeKinds)
                : SymbolQueryStore.QueryEdgesBySource(conns, frontier, CallEdgeKinds);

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
        var memberMap = SymbolQueryStore.LoadMembersByIds(conns, nodeIds);
        var typeMap = SymbolQueryStore.LoadTypesByIds(conns, nodeIds);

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
                loc = SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            }
            else if (typeMap.TryGetValue(nodeId, out var t))
            {
                ns = t.Namespace;
                display = t.FullName;
                loc = SymbolQueryFormatting.FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
            }
            else
            {
                ns = InferNamespaceFromId(nodeId);
                display = SymbolId.StripPrefix(nodeId);
                loc = "external";
            }

            if (!SymbolQueryFormatting.MatchesNamespace(ns, nsFilter))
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
            loc = SymbolQueryFormatting.FormatLocation(m.SourceFile, m.StartLine, m.Assembly);
            return true;
        }

        if (typeMap.TryGetValue(id, out var t))
        {
            ns = t.Namespace;
            display = t.FullName;
            loc = SymbolQueryFormatting.FormatLocation(t.SourceFile, t.StartLine, t.Assembly);
            return true;
        }

        ns = null;
        display = string.Empty;
        loc = string.Empty;
        return false;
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
}
