using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Diff;

/// <summary>
/// Compares two indexed game builds (<c>symbols.db</c> and decompiled source caches)
/// to report added, removed, renamed, signature-changed, and body-changed types and members.
/// </summary>
public static class CodeDiffService
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
    public const int DefaultSourceDiffMaxLines = 80;
    private const int DiffContextLines = 2;
    private const double TypeRenameOverlapThreshold = 0.60;

    private static readonly string[] ModdingNamespaces = ["Verse", "RimWorld"];

    /// <summary>Compares <paramref name="oldBuild"/> and <paramref name="newBuild"/>.</summary>
    public static CodeDiffResult Diff(
        SourceIndexHandle oldBuild,
        SourceIndexHandle newBuild,
        CodeDiffRequest? request = null)
    {
        ArgumentNullException.ThrowIfNull(oldBuild);
        ArgumentNullException.ThrowIfNull(newBuild);

        request ??= new CodeDiffRequest();

        if (!File.Exists(oldBuild.SymbolsDbPath))
        {
            return ErrorResult(
                oldBuild.BuildKey,
                newBuild.BuildKey,
                $"Old build symbols database not found: {oldBuild.SymbolsDbPath}");
        }

        if (!File.Exists(newBuild.SymbolsDbPath))
        {
            return ErrorResult(
                oldBuild.BuildKey,
                newBuild.BuildKey,
                $"New build symbols database not found: {newBuild.SymbolsDbPath}");
        }

        var oldSnapshot = LoadSnapshot(oldBuild.SymbolsDbPath);
        var newSnapshot = LoadSnapshot(newBuild.SymbolsDbPath);

        var typeEntries = DiffTypes(oldSnapshot, newSnapshot, out var renamedTypeOldToNew);
        var memberEntries = DiffMembers(oldSnapshot, newSnapshot, renamedTypeOldToNew);

        var modFilter = LoadModTouchedFilter(request, newBuild);
        var nsFilter = string.IsNullOrWhiteSpace(request.NamespaceFilter) ? null : request.NamespaceFilter.Trim();
        var typeFilter = string.IsNullOrWhiteSpace(request.TypeFilter) ? null : request.TypeFilter.Trim();

        var filteredTypes = typeEntries
            .Where(t => MatchesNamespace(t.Item.Namespace, nsFilter))
            .Where(t => MatchesTypeFilter(t.Item.FullName, t.Item.NewFullName, typeFilter))
            .Where(t => MatchesModFilter(modFilter, t.Item.OldId, t.Item.NewId, t.Item.Namespace, t.Accessibility))
            .Select(t => t.Item)
            .OrderBy(t => t.Kind)
            .ThenBy(t => t.Namespace, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var filteredMembers = memberEntries
            .Where(m => MatchesNamespace(m.Item.Namespace, nsFilter))
            .Where(m => MatchesTypeFilter(m.Item.TypeFullName, null, typeFilter))
            .Where(m => MatchesModFilter(modFilter, m.Item.OldId, m.Item.NewId, m.Item.Namespace, m.Accessibility))
            .Select(m => m.Item)
            .OrderBy(m => m.Kind)
            .ThenBy(m => m.Namespace, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.TypeFullName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.NewSignature ?? m.OldSignature ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var byNamespace = BuildNamespaceSummary(filteredTypes, filteredMembers);
        var totalTypes = filteredTypes.Count;
        var totalMembers = filteredMembers.Count;
        var totalChanges = totalTypes + totalMembers;

        var showDetails = request.IncludeDetails || typeFilter is not null;
        if (!showDetails)
        {
            var summaryHint = totalChanges > 0
                ? $"Summary only ({totalTypes} type changes, {totalMembers} member changes). Pass IncludeDetails=true or TypeFilter to inspect individual changes."
                : null;

            return new CodeDiffResult(
                Ok: true,
                OldBuildKey: oldBuild.BuildKey,
                NewBuildKey: newBuild.BuildKey,
                TotalTypeChanges: totalTypes,
                TotalMemberChanges: totalMembers,
                ByNamespace: byNamespace,
                TypeChanges: [],
                MemberChanges: [],
                LeftOut: totalChanges,
                Hint: summaryHint,
                Error: null);
        }

        var limit = Math.Clamp(request.Limit <= 0 ? DefaultLimit : request.Limit, 1, MaxLimit);
        var takenTypes = filteredTypes.Take(limit).ToList();
        var remaining = Math.Max(0, limit - takenTypes.Count);
        var takenMembers = filteredMembers.Take(remaining).ToList();

        if (request.IncludeSourceDiff && takenMembers.Count > 0)
        {
            for (var i = 0; i < takenMembers.Count; i++)
            {
                var item = takenMembers[i];
                if (item.OldId is null || item.NewId is null)
                    continue;

                var diff = BuildCompactSourceDiff(oldBuild, item.OldId, newBuild, item.NewId);
                if (diff is not null)
                    takenMembers[i] = item with { SourceDiff = diff };
            }
        }

        var shown = takenTypes.Count + takenMembers.Count;
        var leftOut = totalChanges - shown;
        var hint = leftOut > 0
            ? $"Showing {shown} of {totalChanges} changes ({leftOut} omitted). Narrow with NamespaceFilter, TypeFilter, or OnlyModTouched, or increase Limit."
            : null;

        return new CodeDiffResult(
            Ok: true,
            OldBuildKey: oldBuild.BuildKey,
            NewBuildKey: newBuild.BuildKey,
            TotalTypeChanges: totalTypes,
            TotalMemberChanges: totalMembers,
            ByNamespace: byNamespace,
            TypeChanges: takenTypes,
            MemberChanges: takenMembers,
            LeftOut: leftOut,
            Hint: hint,
            Error: null);
    }

    /// <summary>
    /// Reads decompiled C# member slices from <paramref name="oldBuild"/> and <paramref name="newBuild"/>
    /// (triggering <see cref="SourceIndexHandle.EnsureTypeDecompiled"/> if needed) and returns a compact
    /// unified diff with 2 lines of context, capped at <paramref name="maxLines"/>.
    /// </summary>
    public static string? BuildCompactSourceDiff(
        SourceIndexHandle oldBuild,
        string oldMemberId,
        SourceIndexHandle newBuild,
        string newMemberId,
        int maxLines = DefaultSourceDiffMaxLines)
    {
        ArgumentNullException.ThrowIfNull(oldBuild);
        ArgumentNullException.ThrowIfNull(newBuild);
        ArgumentException.ThrowIfNullOrWhiteSpace(oldMemberId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newMemberId);

        var oldLines = ReadMemberSourceLines(oldBuild, oldMemberId);
        var newLines = ReadMemberSourceLines(newBuild, newMemberId);
        if (oldLines is null || newLines is null)
            return null;

        return BuildUnifiedDiff(oldLines, newLines, Math.Max(1, maxLines));
    }

    /// <summary>Formats a summary-first human-readable report of <paramref name="result"/>.</summary>
    public static string FormatReport(CodeDiffResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.Ok)
            return $"Error: {result.Error}";

        var sb = new StringBuilder();
        sb.AppendLine($"Code diff: {result.OldBuildKey} -> {result.NewBuildKey}");
        sb.AppendLine($"Total changes: {result.TotalTypeChanges} types, {result.TotalMemberChanges} members");

        if (result.ByNamespace.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Namespace summary:");
            sb.AppendLine("Namespace | +Types | -Types | ~Types | +Members | -Members | ~Members | Sig | Body");
            foreach (var ns in result.ByNamespace)
            {
                var nsLabel = string.IsNullOrEmpty(ns.Namespace) ? "(global)" : ns.Namespace;
                sb.AppendLine(
                    $"{nsLabel} | {ns.TypesAdded} | {ns.TypesRemoved} | {ns.TypesRenamed} | {ns.MembersAdded} | {ns.MembersRemoved} | {ns.MembersRenamed} | {ns.SignatureChanged} | {ns.BodyChanged}");
            }
        }

        if (result.TypeChanges.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Type changes:");
            foreach (var t in result.TypeChanges)
            {
                var name = t.Kind == CodeChangeKind.Renamed && t.NewFullName is not null
                    ? $"{t.FullName} -> {t.NewFullName}"
                    : t.FullName;
                sb.AppendLine($"  [{t.Kind}] {t.TypeKind} {name} ({t.Assembly})");
            }
        }

        if (result.MemberChanges.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Member changes:");
            foreach (var m in result.MemberChanges)
            {
                var sig = m.Kind switch
                {
                    CodeChangeKind.Added => m.NewSignature,
                    CodeChangeKind.Removed => m.OldSignature,
                    CodeChangeKind.Renamed or CodeChangeKind.SignatureChanged => $"{m.OldSignature} -> {m.NewSignature}",
                    _ => m.NewSignature ?? m.OldSignature
                };
                sb.AppendLine($"  [{m.Kind}] {m.TypeFullName}.{sig}");

                if (!string.IsNullOrEmpty(m.SourceDiff))
                {
                    foreach (var line in m.SourceDiff.Split('\n'))
                        sb.AppendLine($"    {line}");
                }
            }
        }

        if (!string.IsNullOrEmpty(result.Hint))
        {
            sb.AppendLine();
            sb.AppendLine(result.Hint);
        }

        return sb.ToString().TrimEnd();
    }

    private static List<(TypeDiffItem Item, string Accessibility)> DiffTypes(
        DbSnapshot oldSnap,
        DbSnapshot newSnap,
        out Dictionary<string, string> renamedTypeOldToNew)
    {
        renamedTypeOldToNew = new Dictionary<string, string>(StringComparer.Ordinal);
        var results = new List<(TypeDiffItem Item, string Accessibility)>();

        var unmatchedOld = new List<TypeRecord>();
        var unmatchedNew = new List<TypeRecord>();

        foreach (var oldType in oldSnap.Types.Values)
        {
            if (!newSnap.Types.ContainsKey(oldType.Id))
                unmatchedOld.Add(oldType);
        }

        foreach (var newType in newSnap.Types.Values)
        {
            if (!oldSnap.Types.ContainsKey(newType.Id))
                unmatchedNew.Add(newType);
        }

        // Build global frequency maps of non-empty IL hashes among unmatched types
        // to identify unique non-trivial hashes for single-member rename matching.
        var oldHashFreq = CountUnmatchedIlHashes(unmatchedOld, oldSnap.MembersByType);
        var newHashFreq = CountUnmatchedIlHashes(unmatchedNew, newSnap.MembersByType);

        var candidates = new List<(TypeRecord Old, TypeRecord New, double Score, int SharedCount)>();
        foreach (var oldType in unmatchedOld)
        {
            oldSnap.MembersByType.TryGetValue(oldType.Id, out var oldMembers);
            foreach (var newType in unmatchedNew)
            {
                if (!string.Equals(oldType.Assembly, newType.Assembly, StringComparison.Ordinal) ||
                    !string.Equals(oldType.Kind, newType.Kind, StringComparison.Ordinal))
                {
                    continue;
                }

                newSnap.MembersByType.TryGetValue(newType.Id, out var newMembers);
                if (TryScoreTypeRename(oldMembers, newMembers, oldHashFreq, newHashFreq, out var score, out var sharedCount))
                    candidates.Add((oldType, newType, score, sharedCount));
            }
        }

        var pairedOld = new HashSet<string>(StringComparer.Ordinal);
        var pairedNew = new HashSet<string>(StringComparer.Ordinal);

        foreach (var candidate in candidates
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.SharedCount)
            .ThenBy(c => c.Old.FullName, StringComparer.Ordinal))
        {
            if (!pairedOld.Add(candidate.Old.Id) || !pairedNew.Add(candidate.New.Id))
            {
                pairedOld.Remove(candidate.Old.Id);
                continue;
            }

            renamedTypeOldToNew[candidate.Old.Id] = candidate.New.Id;
            results.Add((
                new TypeDiffItem(
                    CodeChangeKind.Renamed,
                    candidate.Old.Id,
                    candidate.New.Id,
                    candidate.Old.FullName,
                    candidate.New.FullName,
                    candidate.New.Namespace,
                    candidate.New.Kind,
                    candidate.New.Assembly),
                CombineAccessibility(candidate.Old.Accessibility, candidate.New.Accessibility)));
        }

        foreach (var oldType in unmatchedOld)
        {
            if (pairedOld.Contains(oldType.Id))
                continue;

            results.Add((
                new TypeDiffItem(
                    CodeChangeKind.Removed,
                    oldType.Id,
                    null,
                    oldType.FullName,
                    null,
                    oldType.Namespace,
                    oldType.Kind,
                    oldType.Assembly),
                oldType.Accessibility));
        }

        foreach (var newType in unmatchedNew)
        {
            if (pairedNew.Contains(newType.Id))
                continue;

            results.Add((
                new TypeDiffItem(
                    CodeChangeKind.Added,
                    null,
                    newType.Id,
                    newType.FullName,
                    null,
                    newType.Namespace,
                    newType.Kind,
                    newType.Assembly),
                newType.Accessibility));
        }

        return results;
    }

    private static Dictionary<string, int> CountUnmatchedIlHashes(
        IReadOnlyList<TypeRecord> unmatchedTypes,
        Dictionary<string, List<MemberRecord>> membersByType)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var type in unmatchedTypes)
        {
            if (!membersByType.TryGetValue(type.Id, out var members))
                continue;

            foreach (var m in members)
            {
                if (!string.IsNullOrEmpty(m.IlHash))
                    counts[m.IlHash] = counts.GetValueOrDefault(m.IlHash) + 1;
            }
        }
        return counts;
    }

    private static bool TryScoreTypeRename(
        List<MemberRecord>? oldMembers,
        List<MemberRecord>? newMembers,
        Dictionary<string, int> oldHashFreq,
        Dictionary<string, int> newHashFreq,
        out double score,
        out int sharedCount)
    {
        score = 0;
        sharedCount = 0;

        if (oldMembers is null || newMembers is null || oldMembers.Count == 0 || newMembers.Count == 0)
            return false;

        var oldHashes = oldMembers.Where(m => !string.IsNullOrEmpty(m.IlHash)).Select(m => m.IlHash!).ToList();
        var newHashes = newMembers.Where(m => !string.IsNullOrEmpty(m.IlHash)).Select(m => m.IlHash!).ToList();

        if (oldHashes.Count > 0 && newHashes.Count > 0)
        {
            sharedCount = CountMultisetIntersection(oldHashes, newHashes);
            var maxCount = Math.Max(oldHashes.Count, newHashes.Count);
            score = (double)sharedCount / maxCount;
            if (score < TypeRenameOverlapThreshold)
                return false;

            if (sharedCount >= 2)
                return true;

            if (sharedCount == 1)
            {
                var sharedHash = oldHashes.First(h => newHashes.Contains(h, StringComparer.Ordinal));
                return oldHashFreq.GetValueOrDefault(sharedHash) == 1 &&
                       newHashFreq.GetValueOrDefault(sharedHash) == 1;
            }

            return false;
        }

        // Fallback when no IL hashes exist (e.g. interfaces, enums, data-only structs)
        var oldSigs = oldMembers.Select(m => $"{m.Kind}|{m.Name}|{m.Signature}").ToList();
        var newSigs = newMembers.Select(m => $"{m.Kind}|{m.Name}|{m.Signature}").ToList();
        sharedCount = CountMultisetIntersection(oldSigs, newSigs);
        if (sharedCount < 2)
            return false;

        score = (double)sharedCount / Math.Max(oldSigs.Count, newSigs.Count);
        return score >= TypeRenameOverlapThreshold;
    }

    private static int CountMultisetIntersection(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var rightCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in right)
            rightCounts[item] = rightCounts.GetValueOrDefault(item) + 1;

        var shared = 0;
        foreach (var item in left)
        {
            if (rightCounts.TryGetValue(item, out var count) && count > 0)
            {
                rightCounts[item] = count - 1;
                shared++;
            }
        }
        return shared;
    }

    private static List<(MemberDiffItem Item, string Accessibility)> DiffMembers(
        DbSnapshot oldSnap,
        DbSnapshot newSnap,
        Dictionary<string, string> renamedTypeOldToNew)
    {
        var results = new List<(MemberDiffItem Item, string Accessibility)>();
        var unmatchedOld = new List<MemberRecord>();
        var unmatchedNew = new List<MemberRecord>();

        // 1. Match by canonical members.id
        foreach (var oldMember in oldSnap.Members.Values)
        {
            if (newSnap.Members.TryGetValue(oldMember.Id, out var newMember))
            {
                var changeKind = ClassifyMatchedMemberChange(oldMember, newMember);
                if (changeKind is not null)
                {
                    var type = newSnap.Types[newMember.TypeId];
                    results.Add((
                        CreateMemberDiffItem(changeKind.Value, oldMember, newMember, type.FullName, type.Namespace),
                        CombineAccessibility(oldMember.Accessibility, newMember.Accessibility)));
                }
            }
            else
            {
                unmatchedOld.Add(oldMember);
            }
        }

        foreach (var newMember in newSnap.Members.Values)
        {
            if (!oldSnap.Members.ContainsKey(newMember.Id))
                unmatchedNew.Add(newMember);
        }

        // Helper to map an old member's type_id to its corresponding new type_id
        string MapOldTypeId(string oldTypeId) =>
            renamedTypeOldToNew.TryGetValue(oldTypeId, out var mapped) ? mapped : oldTypeId;

        var matchedOldIds = new HashSet<string>(StringComparer.Ordinal);
        var matchedNewIds = new HashSet<string>(StringComparer.Ordinal);

        // 2. For members on renamed types, match identical signatures first so unchanged
        //    or body-changed members aren't misclassified as SignatureChanged.
        if (renamedTypeOldToNew.Count > 0)
        {
            var newByTypeSig = unmatchedNew
                .GroupBy(m => (m.TypeId, m.Kind, m.Name, m.Signature))
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var oldMember in unmatchedOld)
            {
                if (!renamedTypeOldToNew.TryGetValue(oldMember.TypeId, out var mappedTypeId))
                    continue;

                var key = (mappedTypeId, oldMember.Kind, oldMember.Name, oldMember.Signature);
                if (!newByTypeSig.TryGetValue(key, out var candidates))
                    continue;

                var newMember = candidates.FirstOrDefault(c => !matchedNewIds.Contains(c.Id));
                if (newMember is null)
                    continue;

                matchedOldIds.Add(oldMember.Id);
                matchedNewIds.Add(newMember.Id);

                var changeKind = ClassifyMatchedMemberChange(oldMember, newMember);
                if (changeKind is not null)
                {
                    var type = newSnap.Types[newMember.TypeId];
                    results.Add((
                        CreateMemberDiffItem(changeKind.Value, oldMember, newMember, type.FullName, type.Namespace),
                        CombineAccessibility(oldMember.Accessibility, newMember.Accessibility)));
                }
            }
        }

        // 3. Signature changes on same (mapped_type_id, name, kind)
        var sigCandidates = new List<(MemberRecord Old, MemberRecord New, int Score)>();
        var newByTypeNameKind = unmatchedNew
            .Where(m => !matchedNewIds.Contains(m.Id))
            .GroupBy(m => (m.TypeId, m.Name, m.Kind))
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var oldMember in unmatchedOld)
        {
            if (matchedOldIds.Contains(oldMember.Id))
                continue;

            var mappedTypeId = MapOldTypeId(oldMember.TypeId);
            if (!newByTypeNameKind.TryGetValue((mappedTypeId, oldMember.Name, oldMember.Kind), out var candidates))
                continue;

            foreach (var newMember in candidates)
            {
                var score = 1;
                if (!string.IsNullOrEmpty(oldMember.IlHash) &&
                    string.Equals(oldMember.IlHash, newMember.IlHash, StringComparison.Ordinal))
                {
                    score += 4;
                }
                if (string.Equals(oldMember.ReturnTypeId, newMember.ReturnTypeId, StringComparison.Ordinal))
                    score += 2;

                sigCandidates.Add((oldMember, newMember, score));
            }
        }

        foreach (var cand in sigCandidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Old.Id, StringComparer.Ordinal))
        {
            if (!matchedOldIds.Add(cand.Old.Id) || !matchedNewIds.Add(cand.New.Id))
            {
                matchedOldIds.Remove(cand.Old.Id);
                continue;
            }

            var type = newSnap.Types[cand.New.TypeId];
            results.Add((
                CreateMemberDiffItem(CodeChangeKind.SignatureChanged, cand.Old, cand.New, type.FullName, type.Namespace),
                CombineAccessibility(cand.Old.Accessibility, cand.New.Accessibility)));
        }

        // 4. Member rename heuristic: remaining unmatched removed & added methods/properties
        //    on the same (mapped_type_id, kind) with unique identical non-null il_hash and same return_type_id.
        var remOldByTypeKind = unmatchedOld
            .Where(m => !matchedOldIds.Contains(m.Id) &&
                        !string.IsNullOrEmpty(m.IlHash) &&
                        m.Kind is MemberKinds.Method or MemberKinds.Property)
            .GroupBy(m => (TypeId: MapOldTypeId(m.TypeId), m.Kind))
            .ToDictionary(g => g.Key, g => g.ToList());

        var remNewByTypeKind = unmatchedNew
            .Where(m => !matchedNewIds.Contains(m.Id) &&
                        !string.IsNullOrEmpty(m.IlHash) &&
                        m.Kind is MemberKinds.Method or MemberKinds.Property)
            .GroupBy(m => (m.TypeId, m.Kind))
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var (key, oldList) in remOldByTypeKind)
        {
            if (!remNewByTypeKind.TryGetValue(key, out var newList))
                continue;

            var oldUniqueByHash = oldList
                .GroupBy(m => m.IlHash!, StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var newUniqueByHash = newList
                .GroupBy(m => m.IlHash!, StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            foreach (var (hash, oldMember) in oldUniqueByHash)
            {
                if (!newUniqueByHash.TryGetValue(hash, out var newMember))
                    continue;

                if (!string.Equals(oldMember.ReturnTypeId, newMember.ReturnTypeId, StringComparison.Ordinal))
                    continue;

                matchedOldIds.Add(oldMember.Id);
                matchedNewIds.Add(newMember.Id);

                var type = newSnap.Types[newMember.TypeId];
                results.Add((
                    CreateMemberDiffItem(CodeChangeKind.Renamed, oldMember, newMember, type.FullName, type.Namespace),
                    CombineAccessibility(oldMember.Accessibility, newMember.Accessibility)));
            }
        }

        // 5. Remaining unmatched members -> Removed / Added
        foreach (var oldMember in unmatchedOld)
        {
            if (matchedOldIds.Contains(oldMember.Id))
                continue;

            var type = oldSnap.Types[oldMember.TypeId];
            results.Add((
                new MemberDiffItem(
                    CodeChangeKind.Removed,
                    oldMember.Id,
                    null,
                    type.FullName,
                    type.Namespace,
                    oldMember.Kind,
                    oldMember.Signature,
                    null,
                    oldMember.IlHash,
                    null,
                    null),
                oldMember.Accessibility));
        }

        foreach (var newMember in unmatchedNew)
        {
            if (matchedNewIds.Contains(newMember.Id))
                continue;

            var type = newSnap.Types[newMember.TypeId];
            results.Add((
                new MemberDiffItem(
                    CodeChangeKind.Added,
                    null,
                    newMember.Id,
                    type.FullName,
                    type.Namespace,
                    newMember.Kind,
                    null,
                    newMember.Signature,
                    null,
                    newMember.IlHash,
                    null),
                newMember.Accessibility));
        }

        return results;
    }

    private static CodeChangeKind? ClassifyMatchedMemberChange(MemberRecord oldMember, MemberRecord newMember)
    {
        if (!string.Equals(oldMember.IlHash, newMember.IlHash, StringComparison.Ordinal))
            return CodeChangeKind.BodyChanged;

        if (!string.Equals(oldMember.ReturnTypeId, newMember.ReturnTypeId, StringComparison.Ordinal) ||
            !string.Equals(oldMember.Accessibility, newMember.Accessibility, StringComparison.Ordinal) ||
            oldMember.IsStatic != newMember.IsStatic)
        {
            return CodeChangeKind.SignatureChanged;
        }

        return null;
    }

    private static MemberDiffItem CreateMemberDiffItem(
        CodeChangeKind kind,
        MemberRecord oldMember,
        MemberRecord newMember,
        string typeFullName,
        string ns) =>
        new(
            kind,
            oldMember.Id,
            newMember.Id,
            typeFullName,
            ns,
            newMember.Kind,
            oldMember.Signature,
            newMember.Signature,
            oldMember.IlHash,
            newMember.IlHash,
            null);

    private static List<NamespaceDiffCount> BuildNamespaceSummary(
        IReadOnlyList<TypeDiffItem> types,
        IReadOnlyList<MemberDiffItem> members)
    {
        var map = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

        int[] GetOrCreate(string ns)
        {
            if (!map.TryGetValue(ns, out var counts))
            {
                counts = new int[8];
                map[ns] = counts;
            }
            return counts;
        }

        foreach (var t in types)
        {
            var counts = GetOrCreate(t.Namespace);
            switch (t.Kind)
            {
                case CodeChangeKind.Added:
                    counts[0]++;
                    break;
                case CodeChangeKind.Removed:
                    counts[1]++;
                    break;
                case CodeChangeKind.Renamed:
                    counts[2]++;
                    break;
            }
        }

        foreach (var m in members)
        {
            var counts = GetOrCreate(m.Namespace);
            switch (m.Kind)
            {
                case CodeChangeKind.Added:
                    counts[3]++;
                    break;
                case CodeChangeKind.Removed:
                    counts[4]++;
                    break;
                case CodeChangeKind.Renamed:
                    counts[5]++;
                    break;
                case CodeChangeKind.SignatureChanged:
                    counts[6]++;
                    break;
                case CodeChangeKind.BodyChanged:
                    counts[7]++;
                    break;
            }
        }

        return map
            .Select(kvp => new NamespaceDiffCount(
                kvp.Key,
                kvp.Value[0],
                kvp.Value[1],
                kvp.Value[2],
                kvp.Value[3],
                kvp.Value[4],
                kvp.Value[5],
                kvp.Value[6],
                kvp.Value[7]))
            .OrderByDescending(c =>
                c.TypesAdded + c.TypesRemoved + c.TypesRenamed +
                c.MembersAdded + c.MembersRemoved + c.MembersRenamed +
                c.SignatureChanged + c.BodyChanged)
            .ThenBy(c => c.Namespace, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static ModTouchedFilter LoadModTouchedFilter(CodeDiffRequest request, SourceIndexHandle newBuild)
    {
        if (!request.OnlyModTouched)
            return ModTouchedFilter.None;

        var modsDbPath = !string.IsNullOrWhiteSpace(request.ModsSymbolsDbPath)
            ? request.ModsSymbolsDbPath
            : newBuild.ModsSymbolsDbPath;

        if (string.IsNullOrWhiteSpace(modsDbPath) || !File.Exists(modsDbPath))
            return ModTouchedFilter.FallbackHeuristic;

        var touchedIds = new HashSet<string>(StringComparer.Ordinal);
        using var conn = SymbolGraphSchema.Open(modsDbPath, readOnly: true);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT target_id FROM edges
            UNION
            SELECT DISTINCT target_id FROM attributes;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
                touchedIds.Add(reader.GetString(0));
        }

        return new ModTouchedFilter(Enabled: true, UseFallback: false, TouchedIds: touchedIds);
    }

    private static bool MatchesNamespace(string? ns, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return true;
        if (string.IsNullOrEmpty(ns))
            return false;

        var normalized = filter.TrimEnd('.');
        return ns.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
               ns.StartsWith(normalized + ".", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesTypeFilter(string fullName, string? newFullName, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return true;

        if (fullName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            return true;

        return newFullName is not null &&
               newFullName.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesModFilter(
        ModTouchedFilter filter,
        string? oldId,
        string? newId,
        string ns,
        string accessibility)
    {
        if (!filter.Enabled)
            return true;

        if (!filter.UseFallback)
        {
            return (oldId is not null && filter.TouchedIds!.Contains(oldId)) ||
                   (newId is not null && filter.TouchedIds!.Contains(newId));
        }

        var inModdingNs = ModdingNamespaces.Any(prefix => MatchesNamespace(ns, prefix));
        if (!inModdingNs)
            return false;

        return accessibility is "public" or "protected" or "protected_internal";
    }

    private static string CombineAccessibility(string oldAcc, string newAcc) =>
        newAcc is "public" or "protected" or "protected_internal" ? newAcc : oldAcc;

    private static DbSnapshot LoadSnapshot(string dbPath)
    {
        var types = new Dictionary<string, TypeRecord>(StringComparer.Ordinal);
        var members = new Dictionary<string, MemberRecord>(StringComparer.Ordinal);
        var membersByType = new Dictionary<string, List<MemberRecord>>(StringComparer.Ordinal);

        using var conn = SymbolGraphSchema.Open(dbPath, readOnly: true);

        using (var typeCmd = conn.CreateCommand())
        {
            typeCmd.CommandText = """
                SELECT id, assembly, namespace, full_name, kind, accessibility
                FROM types;
                """;
            using var reader = typeCmd.ExecuteReader();
            while (reader.Read())
            {
                var row = new TypeRecord(
                    Id: reader.GetString(0),
                    Assembly: reader.GetString(1),
                    Namespace: reader.GetString(2),
                    FullName: reader.GetString(3),
                    Kind: reader.GetString(4),
                    Accessibility: reader.GetString(5));
                types[row.Id] = row;
            }
        }

        using (var memberCmd = conn.CreateCommand())
        {
            memberCmd.CommandText = """
                SELECT id, type_id, kind, name, signature, return_type_id, accessibility, is_static, il_hash
                FROM members;
                """;
            using var reader = memberCmd.ExecuteReader();
            while (reader.Read())
            {
                var row = new MemberRecord(
                    Id: reader.GetString(0),
                    TypeId: reader.GetString(1),
                    Kind: reader.GetString(2),
                    Name: reader.GetString(3),
                    Signature: reader.GetString(4),
                    ReturnTypeId: reader.IsDBNull(5) ? null : reader.GetString(5),
                    Accessibility: reader.GetString(6),
                    IsStatic: reader.GetInt32(7) != 0,
                    IlHash: reader.IsDBNull(8) ? null : reader.GetString(8));
                members[row.Id] = row;

                if (!membersByType.TryGetValue(row.TypeId, out var list))
                {
                    list = [];
                    membersByType[row.TypeId] = list;
                }
                list.Add(row);
            }
        }

        return new DbSnapshot(types, members, membersByType);
    }

    private static string[]? ReadMemberSourceLines(SourceIndexHandle handle, string memberId)
    {
        string? typeId;
        string? sourceFile;
        int? startLine;
        int? endLine;
        string? topLevelTypeId = null;

        using (var conn = SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true))
        {
            if (!TryGetMemberLocation(conn, memberId, out typeId, out sourceFile, out startLine, out endLine))
                return null;

            var diskPath = ResolveDiskPath(handle.SourceDir, sourceFile);
            if (string.IsNullOrWhiteSpace(sourceFile) || startLine is null || endLine is null ||
                diskPath is null || !File.Exists(diskPath))
            {
                if (handle.EnsureTypeDecompiled is not null && typeId is not null)
                    topLevelTypeId = FindTopLevelTypeId(conn, typeId);
            }
            else
            {
                return SliceFileLines(diskPath, startLine.Value, endLine.Value);
            }
        }

        if (topLevelTypeId is null || handle.EnsureTypeDecompiled is null)
            return null;

        // EnsureTypeDecompiled may write to SQLite; keep no connection open across this call.
        handle.EnsureTypeDecompiled(topLevelTypeId);

        using (var conn = SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true))
        {
            if (!TryGetMemberLocation(conn, memberId, out _, out sourceFile, out startLine, out endLine))
                return null;
        }

        var refreshedPath = ResolveDiskPath(handle.SourceDir, sourceFile);
        if (string.IsNullOrWhiteSpace(sourceFile) || startLine is null || endLine is null ||
            refreshedPath is null || !File.Exists(refreshedPath))
        {
            return null;
        }

        return SliceFileLines(refreshedPath, startLine.Value, endLine.Value);
    }

    private static bool TryGetMemberLocation(
        SqliteConnection conn,
        string memberId,
        out string? typeId,
        out string? sourceFile,
        out int? startLine,
        out int? endLine)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT type_id, source_file, start_line, end_line
            FROM members
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", memberId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            typeId = null;
            sourceFile = null;
            startLine = null;
            endLine = null;
            return false;
        }

        typeId = reader.GetString(0);
        sourceFile = reader.IsDBNull(1) ? null : reader.GetString(1);
        startLine = reader.IsDBNull(2) ? null : reader.GetInt32(2);
        endLine = reader.IsDBNull(3) ? null : reader.GetInt32(3);
        return true;
    }

    private static string FindTopLevelTypeId(SqliteConnection conn, string typeId)
    {
        var current = typeId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (visited.Add(current))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT declaring_type_id FROM types WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", current);
            var parent = cmd.ExecuteScalar() as string;
            if (string.IsNullOrEmpty(parent))
                return current;

            current = parent;
        }
        return current;
    }

    private static string? ResolveDiskPath(string sourceDir, string? sourceFile)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(sourceFile))
            return null;

        var root = Path.GetFullPath(sourceDir);
        var full = Path.GetFullPath(Path.Combine(root, sourceFile));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !string.Equals(full, root, StringComparison.Ordinal))
        {
            return null;
        }

        return full;
    }

    private static string[]? SliceFileLines(string path, int startLine, int endLine)
    {
        var allLines = File.ReadAllLines(path);
        if (allLines.Length == 0)
            return null;

        var start = Math.Clamp(startLine, 1, allLines.Length);
        var end = Math.Clamp(endLine, start, allLines.Length);
        return allLines[(start - 1)..end];
    }

    private static string? BuildUnifiedDiff(string[] oldLines, string[] newLines, int maxLines)
    {
        var ops = ComputeEditScript(oldLines, newLines);
        if (!ops.Any(op => op.Kind != DiffOpKind.Equal))
            return null;

        // Identify changed indices in ops
        var changedIndices = new List<int>();
        for (var i = 0; i < ops.Count; i++)
        {
            if (ops[i].Kind != DiffOpKind.Equal)
                changedIndices.Add(i);
        }

        // Group changed ops into hunks with DiffContextLines of context
        var hunks = new List<(int StartOp, int EndOp)>();
        var hunkStart = Math.Max(0, changedIndices[0] - DiffContextLines);
        var hunkEnd = Math.Min(ops.Count - 1, changedIndices[0] + DiffContextLines);

        for (var idx = 1; idx < changedIndices.Count; idx++)
        {
            var nextStart = Math.Max(0, changedIndices[idx] - DiffContextLines);
            var nextEnd = Math.Min(ops.Count - 1, changedIndices[idx] + DiffContextLines);
            if (nextStart <= hunkEnd + 1)
            {
                hunkEnd = nextEnd;
            }
            else
            {
                hunks.Add((hunkStart, hunkEnd));
                hunkStart = nextStart;
                hunkEnd = nextEnd;
            }
        }
        hunks.Add((hunkStart, hunkEnd));

        var outputLines = new List<string>();
        foreach (var (startOp, endOp) in hunks)
        {
            var oldStart = ops[startOp].OldLine;
            var newStart = ops[startOp].NewLine;
            var oldCount = 0;
            var newCount = 0;
            for (var i = startOp; i <= endOp; i++)
            {
                if (ops[i].Kind != DiffOpKind.Insert)
                    oldCount++;
                if (ops[i].Kind != DiffOpKind.Delete)
                    newCount++;
            }

            outputLines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@"));

            for (var i = startOp; i <= endOp; i++)
            {
                var op = ops[i];
                var line = op.Kind switch
                {
                    DiffOpKind.Equal => $" {op.Text}",
                    DiffOpKind.Delete => $"-{op.Text}",
                    DiffOpKind.Insert => $"+{op.Text}",
                    _ => op.Text
                };
                outputLines.Add(line);
            }
        }

        if (outputLines.Count > maxLines)
        {
            var truncated = outputLines.Take(Math.Max(1, maxLines - 1)).ToList();
            truncated.Add("... (diff truncated)");
            return string.Join("\n", truncated);
        }

        return string.Join("\n", outputLines);
    }

    private static List<DiffOp> ComputeEditScript(string[] oldLines, string[] newLines)
    {
        var n = oldLines.Length;
        var m = newLines.Length;

        // Guard against quadratic blowup on extraordinarily large members
        if ((long)n * m > 1_000_000)
            return ComputeFallbackEditScript(oldLines, newLines);

        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(oldLines[i], newLines[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var ops = new List<DiffOp>(n + m);
        var x = 0;
        var y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(oldLines[x], newLines[y], StringComparison.Ordinal))
            {
                ops.Add(new DiffOp(DiffOpKind.Equal, x + 1, y + 1, oldLines[x]));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                ops.Add(new DiffOp(DiffOpKind.Delete, x + 1, y + 1, oldLines[x]));
                x++;
            }
            else
            {
                ops.Add(new DiffOp(DiffOpKind.Insert, x + 1, y + 1, newLines[y]));
                y++;
            }
        }

        while (x < n)
        {
            ops.Add(new DiffOp(DiffOpKind.Delete, x + 1, y + 1, oldLines[x]));
            x++;
        }

        while (y < m)
        {
            ops.Add(new DiffOp(DiffOpKind.Insert, x + 1, y + 1, newLines[y]));
            y++;
        }

        return ops;
    }

    private static List<DiffOp> ComputeFallbackEditScript(string[] oldLines, string[] newLines)
    {
        var ops = new List<DiffOp>();
        var prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length &&
               string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            ops.Add(new DiffOp(DiffOpKind.Equal, prefix + 1, prefix + 1, oldLines[prefix]));
            prefix++;
        }

        var oldEnd = oldLines.Length - 1;
        var newEnd = newLines.Length - 1;
        var suffixOps = new List<DiffOp>();
        while (oldEnd >= prefix && newEnd >= prefix &&
               string.Equals(oldLines[oldEnd], newLines[newEnd], StringComparison.Ordinal))
        {
            suffixOps.Add(new DiffOp(DiffOpKind.Equal, oldEnd + 1, newEnd + 1, oldLines[oldEnd]));
            oldEnd--;
            newEnd--;
        }

        for (var i = prefix; i <= oldEnd; i++)
            ops.Add(new DiffOp(DiffOpKind.Delete, i + 1, prefix + 1, oldLines[i]));

        for (var j = prefix; j <= newEnd; j++)
            ops.Add(new DiffOp(DiffOpKind.Insert, oldEnd + 2, j + 1, newLines[j]));

        suffixOps.Reverse();
        ops.AddRange(suffixOps);
        return ops;
    }

    private static CodeDiffResult ErrorResult(string oldBuildKey, string newBuildKey, string error) =>
        new(
            Ok: false,
            OldBuildKey: oldBuildKey,
            NewBuildKey: newBuildKey,
            TotalTypeChanges: 0,
            TotalMemberChanges: 0,
            ByNamespace: [],
            TypeChanges: [],
            MemberChanges: [],
            LeftOut: 0,
            Hint: null,
            Error: error);

    private sealed record TypeRecord(
        string Id,
        string Assembly,
        string Namespace,
        string FullName,
        string Kind,
        string Accessibility);

    private sealed record MemberRecord(
        string Id,
        string TypeId,
        string Kind,
        string Name,
        string Signature,
        string? ReturnTypeId,
        string Accessibility,
        bool IsStatic,
        string? IlHash);

    private sealed record DbSnapshot(
        Dictionary<string, TypeRecord> Types,
        Dictionary<string, MemberRecord> Members,
        Dictionary<string, List<MemberRecord>> MembersByType);

    private readonly record struct ModTouchedFilter(
        bool Enabled,
        bool UseFallback,
        HashSet<string>? TouchedIds)
    {
        public static readonly ModTouchedFilter None = new(false, false, null);
        public static readonly ModTouchedFilter FallbackHeuristic = new(true, true, null);
    }

    private enum DiffOpKind
    {
        Equal,
        Delete,
        Insert
    }

    private readonly record struct DiffOp(DiffOpKind Kind, int OldLine, int NewLine, string Text);
}
