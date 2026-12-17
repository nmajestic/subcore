using System.Globalization;
using System.Text;

namespace Subcore.Core.Index;

internal static class SymbolQueryFormatting
{
    internal static bool MatchesNamespace(string? ns, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return true;
        if (string.IsNullOrEmpty(ns))
            return false;

        return ns.Equals(filter, StringComparison.OrdinalIgnoreCase) ||
               ns.StartsWith(filter + ".", StringComparison.OrdinalIgnoreCase);
    }

    internal static string FormatLocation(string? sourceFile, int? startLine, string assembly)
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

    internal static SourceQueryResult CappedSuccess(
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

    internal static string FormatBreakdown(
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

    internal static SourceQueryResult ErrorResult(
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
}
