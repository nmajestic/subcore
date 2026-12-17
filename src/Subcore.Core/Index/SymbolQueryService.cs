using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

public static class SymbolQueryService
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;
    public const int MaxDepth = 4;
    public const int DefaultMemberSourceMaxLines = 250;
    public const int DefaultWholeTypeSourceMaxLines = 400;

    public static SourceQueryResult Query(SourceIndexHandle handle, SourceQueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(request);

        var action = request.Action?.Trim().ToLowerInvariant() ?? string.Empty;
        var rawTarget = request.Target ?? string.Empty;

        if (string.IsNullOrEmpty(action) || !SourceQueryActions.All.Contains(action))
        {
            return SymbolQueryFormatting.ErrorResult(
                action,
                rawTarget,
                handle.BuildKey,
                $"Unknown action '{request.Action}'. Expected one of: {string.Join(", ", SourceQueryActions.All)}.");
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
            return SymbolQueryFormatting.ErrorResult(action, rawTarget, handle.BuildKey, "Target is required.");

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
                SourceQueryActions.Find => SymbolLookupQueries.ExecuteFind(conns, handle, target, request.Kind, nsFilter, limit),
                SourceQueryActions.Type => SymbolLookupQueries.ExecuteType(conns, handle, target, nsFilter, limit),
                SourceQueryActions.Callers => SymbolGraphQueries.ExecuteCallers(conns, handle, target, nsFilter, depth, limit),
                SourceQueryActions.Callees => SymbolGraphQueries.ExecuteCallees(conns, handle, target, nsFilter, depth, limit),
                SourceQueryActions.Refs => SymbolGraphQueries.ExecuteRefs(conns, handle, target, request.Kind, nsFilter, limit),
                SourceQueryActions.Overrides => SymbolGraphQueries.ExecuteOverrides(conns, handle, target, nsFilter, limit),
                SourceQueryActions.Subtypes => SymbolGraphQueries.ExecuteSubtypes(conns, handle, target, request.Kind, nsFilter, limit),
                SourceQueryActions.Source => SymbolLookupQueries.ExecuteSource(conns, handle, target, request, nsFilter, limit),
                _ => SymbolQueryFormatting.ErrorResult(action, target, handle.BuildKey, $"Unknown action '{action}'.")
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
                SourceQueryActions.Find => SymbolLookupQueries.ExecuteFind(conns, handle, subTarget, kind, nsFilter, sharedLimit),
                SourceQueryActions.Type => SymbolLookupQueries.ExecuteType(conns, handle, subTarget, nsFilter, sharedLimit),
                SourceQueryActions.Refs => SymbolGraphQueries.ExecuteRefs(conns, handle, subTarget, kind, nsFilter, sharedLimit),
                _ => SymbolQueryFormatting.ErrorResult(action, subTarget, handle.BuildKey, $"Batching is not supported for '{action}'."),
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
}
