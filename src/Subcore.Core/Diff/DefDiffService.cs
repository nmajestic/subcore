using System.Text;
using System.Xml.Linq;
using Subcore.Core.Defs;

namespace Subcore.Core.Diff;

public static class DefDiffService
{
    private const int MinLimit = 1;
    private const int MaxLimit = 200;

    private static readonly HashSet<string> RootMetaAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Name",
        "ParentName",
        "Abstract",
        "Inherit",
        "MayRequire",
        "MayRequireAnyOf"
    };

    private static readonly HashSet<string> DescendantMetaAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Inherit",
        "MayRequire",
        "MayRequireAnyOf"
    };

    private sealed record BuildDefEntry(
        string DefType,
        string DefKeyName,
        bool IsAbstract,
        string? ParentName,
        IReadOnlyDictionary<string, string?> ResolvedFields,
        IReadOnlyDictionary<string, string?> RawFields);

    public static DefDiffResult Diff(
        DefDatabaseHandle oldDefs,
        DefDatabaseHandle newDefs,
        DefDiffRequest? request = null,
        IPatchApplicator? patchApplicator = null)
    {
        ArgumentNullException.ThrowIfNull(oldDefs);
        ArgumentNullException.ThrowIfNull(newDefs);

        request ??= new DefDiffRequest();

        if (!File.Exists(oldDefs.GameDefsDbPath))
        {
            return ErrorResult(
                oldDefs.BuildKey,
                newDefs.BuildKey,
                $"Old game defs database not found: {oldDefs.GameDefsDbPath}");
        }

        if (!File.Exists(newDefs.GameDefsDbPath))
        {
            return ErrorResult(
                oldDefs.BuildKey,
                newDefs.BuildKey,
                $"New game defs database not found: {newDefs.GameDefsDbPath}");
        }

        var applicator = patchApplicator ?? new PatchEngine();
        var oldEntries = LoadBuildEntries(oldDefs, applicator);
        var newEntries = LoadBuildEntries(newDefs, applicator);

        var allKeys = new HashSet<(string DefType, string DefKeyName)>(oldEntries.Keys);
        allKeys.UnionWith(newEntries.Keys);

        var allChanges = new List<DefDiffItem>();
        foreach (var key in allKeys)
        {
            var hasOld = oldEntries.TryGetValue(key, out var oldEntry);
            var hasNew = newEntries.TryGetValue(key, out var newEntry);

            if (!hasOld && hasNew && newEntry is not null)
            {
                allChanges.Add(new DefDiffItem(
                    DefChangeKind.Added,
                    newEntry.DefType,
                    newEntry.DefKeyName,
                    newEntry.IsAbstract,
                    OldParentName: null,
                    NewParentName: newEntry.ParentName,
                    ParentChanged: false,
                    FieldChanges: [],
                    XPathImpactNotes: []));
                continue;
            }

            if (hasOld && !hasNew && oldEntry is not null)
            {
                allChanges.Add(new DefDiffItem(
                    DefChangeKind.Removed,
                    oldEntry.DefType,
                    oldEntry.DefKeyName,
                    oldEntry.IsAbstract,
                    OldParentName: oldEntry.ParentName,
                    NewParentName: null,
                    ParentChanged: false,
                    FieldChanges: [],
                    XPathImpactNotes: []));
                continue;
            }

            if (oldEntry is not null && newEntry is not null)
            {
                var diffItem = DiffModified(oldEntry, newEntry);
                if (diffItem is not null)
                    allChanges.Add(diffItem);
            }
        }

        var typeFilter = TrimOrNull(request.DefTypeFilter);
        var nameFilter = TrimOrNull(request.DefNameFilter);

        var filtered = allChanges
            .Where(item =>
                (typeFilter is null || string.Equals(item.DefType, typeFilter, StringComparison.OrdinalIgnoreCase)) &&
                (nameFilter is null || item.DefName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(item => item.DefType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Kind)
            .ThenBy(item => item.DefName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totalAdded = 0;
        var totalRemoved = 0;
        var totalModified = 0;
        var totalXPathImpacts = 0;

        var byTypeMap = new Dictionary<string, (int Added, int Removed, int Modified, int ParentChanged, int HierarchyMoves)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in filtered)
        {
            byTypeMap.TryGetValue(item.DefType, out var counts);
            switch (item.Kind)
            {
                case DefChangeKind.Added:
                    totalAdded++;
                    counts.Added++;
                    break;
                case DefChangeKind.Removed:
                    totalRemoved++;
                    counts.Removed++;
                    break;
                case DefChangeKind.Modified:
                    totalModified++;
                    counts.Modified++;
                    break;
            }

            if (item.ParentChanged)
                counts.ParentChanged++;

            var hierarchyMoves = item.FieldChanges.Count(fc => fc.MovedBetweenParentAndChild);
            counts.HierarchyMoves += hierarchyMoves;
            totalXPathImpacts += item.XPathImpactNotes.Count;

            byTypeMap[item.DefType] = counts;
        }

        var byDefType = byTypeMap
            .Select(kvp => new DefTypeDiffCount(
                kvp.Key,
                kvp.Value.Added,
                kvp.Value.Removed,
                kvp.Value.Modified,
                kvp.Value.ParentChanged,
                kvp.Value.HierarchyMoves))
            .OrderByDescending(t => t.Added + t.Removed + t.Modified)
            .ThenBy(t => t.DefType, StringComparer.OrdinalIgnoreCase)
            .ToList();

        IReadOnlyList<DefDiffItem> changes;
        int leftOut;
        string? hint;

        if (!request.IncludeDetails)
        {
            changes = [];
            leftOut = filtered.Count;
            hint = filtered.Count > 0
                ? "Set IncludeDetails = true to inspect per-def field changes and XPath impact notes."
                : null;
        }
        else
        {
            var cap = Math.Clamp(request.Limit, MinLimit, MaxLimit);
            changes = filtered.Take(cap).ToList();
            leftOut = Math.Max(0, filtered.Count - changes.Count);
            hint = leftOut > 0
                ? $"Narrow results with DefTypeFilter or DefNameFilter, or increase Limit (up to {MaxLimit})."
                : null;
        }

        return new DefDiffResult(
            Ok: true,
            OldBuildKey: oldDefs.BuildKey,
            NewBuildKey: newDefs.BuildKey,
            TotalAdded: totalAdded,
            TotalRemoved: totalRemoved,
            TotalModified: totalModified,
            TotalXPathImpacts: totalXPathImpacts,
            ByDefType: byDefType,
            Changes: changes,
            LeftOut: leftOut,
            Hint: hint,
            Error: null);
    }

    public static string FormatReport(DefDiffResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.Ok)
            return $"Error: {result.Error}";

        var sb = new StringBuilder();
        sb.AppendLine(
            $"Def diff: {result.OldBuildKey} -> {result.NewBuildKey} | " +
            $"+{result.TotalAdded} added, -{result.TotalRemoved} removed, ~{result.TotalModified} modified, " +
            $"{result.TotalXPathImpacts} XPath impact(s).");

        if (result.ByDefType.Count == 0)
        {
            sb.AppendLine("No differences found.");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine("By DefType:");
        foreach (var t in result.ByDefType)
        {
            var hierarchyInfo = t.ParentChanged > 0 || t.HierarchyMoves > 0
                ? $" (parentChanged={t.ParentChanged}, hierarchyMoves={t.HierarchyMoves})"
                : string.Empty;
            sb.AppendLine($"  {t.DefType}: +{t.Added} -{t.Removed} ~{t.Modified}{hierarchyInfo}");
        }

        if (result.Changes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Details:");
            foreach (var c in result.Changes)
            {
                var kindTag = c.Kind switch
                {
                    DefChangeKind.Added => "+",
                    DefChangeKind.Removed => "-",
                    _ => "~"
                };
                var abstractTag = c.IsAbstract ? " [abstract]" : string.Empty;
                var parentTag = c.ParentChanged
                    ? $" (ParentName: '{c.OldParentName ?? "(none)"}' -> '{c.NewParentName ?? "(none)"}')"
                    : string.Empty;

                sb.AppendLine($"  {kindTag} {c.DefType}/{c.DefName}{abstractTag}{parentTag}");

                foreach (var fc in c.FieldChanges)
                {
                    var movePrefix = fc.MovedBetweenParentAndChild ? "[HIERARCHY MOVE] " : string.Empty;
                    var moveSuffix = !string.IsNullOrWhiteSpace(fc.MoveNote) ? $" ({fc.MoveNote})" : string.Empty;
                    sb.AppendLine($"      {movePrefix}{fc.FieldPath}: {fc.OldValue ?? "(null)"} -> {fc.NewValue ?? "(null)"}{moveSuffix}");
                }

                foreach (var note in c.XPathImpactNotes)
                {
                    sb.AppendLine($"      ! XPath impact: {note}");
                }
            }
        }

        if (result.LeftOut > 0)
        {
            sb.AppendLine(result.Hint is not null
                ? $"... {result.LeftOut} more change(s) omitted. {result.Hint}"
                : $"... {result.LeftOut} more change(s) omitted.");
        }

        return sb.ToString().TrimEnd();
    }

    private static DefDiffItem? DiffModified(BuildDefEntry oldEntry, BuildDefEntry newEntry)
    {
        var parentChanged = !string.Equals(oldEntry.ParentName, newEntry.ParentName, StringComparison.Ordinal);
        var fieldChanges = new List<DefFieldChange>();
        var xpathNotes = new List<string>();

        if (parentChanged)
        {
            xpathNotes.Add(
                $"ParentName changed from '{oldEntry.ParentName ?? "(none)"}' to '{newEntry.ParentName ?? "(none)"}'.");
        }

        var allFieldPaths = new SortedSet<string>(oldEntry.ResolvedFields.Keys, StringComparer.Ordinal);
        allFieldPaths.UnionWith(newEntry.ResolvedFields.Keys);

        foreach (var path in allFieldPaths)
        {
            var inOldResolved = oldEntry.ResolvedFields.TryGetValue(path, out var oldVal);
            var inNewResolved = newEntry.ResolvedFields.TryGetValue(path, out var newVal);

            var inOldRaw = oldEntry.RawFields.ContainsKey(path);
            var inNewRaw = newEntry.RawFields.ContainsKey(path);

            var movedChildToParent = inOldRaw && !inNewRaw && inNewResolved;
            var movedParentToChild = !inOldRaw && inOldResolved && inNewRaw;
            var moved = movedChildToParent || movedParentToChild;

            var valueChanged = inOldResolved != inNewResolved ||
                               !string.Equals(oldVal, newVal, StringComparison.Ordinal);

            if (!valueChanged && !moved)
                continue;

            string? moveNote = null;
            if (movedChildToParent)
            {
                moveNote = $"Moved from child def up to parent '{newEntry.ParentName ?? "(inherited)"}'.";
                var valueState = valueChanged ? "changed" : "stayed the same";
                xpathNotes.Add(
                    $"Field '{path}' moved from child def up to parent; XPaths targeting " +
                    $"Defs/{newEntry.DefType}[defName=\"{newEntry.DefKeyName}\"]/{path} will break even though the inherited value {valueState}.");
            }
            else if (movedParentToChild)
            {
                moveNote = $"Moved from parent '{oldEntry.ParentName ?? "(inherited)"}' down into child def.";
                var valueState = valueChanged ? "changed" : "stayed the same";
                xpathNotes.Add(
                    $"Field '{path}' moved from parent down into child def; XPaths targeting " +
                    $"Defs/{newEntry.DefType}[defName=\"{newEntry.DefKeyName}\"]/{path} or its parent may break even though the inherited value {valueState}.");
            }

            fieldChanges.Add(new DefFieldChange(
                path,
                inOldResolved ? oldVal : null,
                inNewResolved ? newVal : null,
                moved,
                moveNote));
        }

        if (!parentChanged && fieldChanges.Count == 0 && oldEntry.IsAbstract == newEntry.IsAbstract)
            return null;

        return new DefDiffItem(
            DefChangeKind.Modified,
            newEntry.DefType,
            newEntry.DefKeyName,
            newEntry.IsAbstract,
            oldEntry.ParentName,
            newEntry.ParentName,
            parentChanged,
            fieldChanges,
            xpathNotes);
    }

    private static Dictionary<(string DefType, string DefKeyName), BuildDefEntry> LoadBuildEntries(
        DefDatabaseHandle handle,
        IPatchApplicator applicator)
    {
        var officialSources = handle.ActiveSources
            .Where(s => s.SourceKind is "core" or "dlc")
            .ToList();

        var activePackageIds = new HashSet<string>(
            officialSources.Select(s => s.ModPackageId),
            StringComparer.OrdinalIgnoreCase);

        var activeModNames = new HashSet<string>(
            officialSources.Select(s => s.ModName),
            StringComparer.OrdinalIgnoreCase);

        var rawDefs = new List<RawDefRow>();
        var patchFiles = new List<DefPatchFileRow>();
        ReadOfficialDatabaseRows(handle.GameDefsDbPath, activePackageIds, rawDefs, patchFiles);

        var loadOrderByPkg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < officialSources.Count; i++)
        {
            loadOrderByPkg[officialSources[i].ModPackageId] = i;
        }

        rawDefs.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, a.StartLine, b.ModPackageId, b.SourceFile, b.StartLine, loadOrderByPkg));
        patchFiles.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, 0, b.ModPackageId, b.SourceFile, 0, loadOrderByPkg));

        // 1. Resolve full inheritance + official DLC patches via DefInheritanceResolver.
        var resolvedDefs = DefInheritanceResolver.ResolveAll(
            rawDefs,
            patchFiles,
            activePackageIds,
            activeModNames,
            DefResolutionMode.AsLoaded,
            applicator,
            activePackageIds);

        // 2. Build post-patch, pre-inheritance raw XML elements so we can detect parent-child field moves.
        var rawDoc = DefInheritanceResolver.BuildRawDefsDocument(rawDefs, activePackageIds, out var keyToRow);
        if (rawDoc.Root is not null && patchFiles.Count > 0)
        {
            rawDoc = applicator.ApplyPatches(
                rawDoc,
                patchFiles,
                activePackageIds,
                activeModNames,
                out _);

            if (rawDoc.Root is not null)
                FilterDocumentMayRequire(rawDoc.Root, activePackageIds);
        }

        var rawByKey = new Dictionary<string, XElement>(StringComparer.Ordinal);
        if (rawDoc.Root is not null)
        {
            foreach (var el in rawDoc.Root.Elements())
            {
                var key = el.Annotation<string>();
                if (key is not null)
                    rawByKey[key] = el;
                else if (keyToRow.Count == 0)
                    continue;
            }
        }

        var result = new Dictionary<(string DefType, string DefKeyName), BuildDefEntry>();
        foreach (var resolved in resolvedDefs)
        {
            var defKeyName = GetDefKeyName(resolved.DefName, resolved.XmlName);
            if (defKeyName is null)
                continue;

            var resolvedFields = FlattenDefFields(resolved.FinalXml);
            var rawFields = rawByKey.TryGetValue(resolved.Key, out var rawEl)
                ? FlattenDefFields(rawEl)
                : new Dictionary<string, string?>(StringComparer.Ordinal);

            result[(resolved.DefType, defKeyName)] = new BuildDefEntry(
                resolved.DefType,
                defKeyName,
                resolved.IsAbstract,
                resolved.ParentName,
                resolvedFields,
                rawFields);
        }

        return result;
    }

    private static string? GetDefKeyName(string? defName, string? xmlName)
    {
        if (!string.IsNullOrWhiteSpace(defName))
            return defName.Trim();

        if (!string.IsNullOrWhiteSpace(xmlName))
            return $"abstract:{xmlName.Trim()}";

        return null;
    }

    private static Dictionary<string, string?> FlattenDefFields(XElement defRoot)
    {
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);

        var rootClass = GetNonMetaAttribute(defRoot, "Class");
        if (rootClass is not null)
            fields["@Class"] = rootClass;

        var siblingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in defRoot.Elements())
        {
            if (child.Name.LocalName.Equals("defName", StringComparison.Ordinal))
                continue;

            var baseName = child.Name.LocalName;
            siblingCounts.TryGetValue(baseName, out var count);
            siblingCounts[baseName] = count + 1;

            var path = count == 0 ? baseName : $"{baseName}[{count}]";
            FlattenElementRecursive(child, path, fields);
        }

        return fields;
    }

    private static void FlattenElementRecursive(
        XElement element,
        string path,
        Dictionary<string, string?> output)
    {
        var classAttr = GetNonMetaAttribute(element, "Class");
        if (!element.HasElements)
        {
            var text = CollapseWhitespace(element.Value);
            var value = (text, classAttr) switch
            {
                (not null, not null) => $"{text} [Class={classAttr}]",
                (null, not null) => $"[Class={classAttr}]",
                (not null, null) => text,
                (null, null) => string.Empty
            };

            output[path] = value;
            return;
        }

        if (classAttr is not null)
            output[$"{path}/@Class"] = classAttr;

        var liIndex = 0;
        var siblingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in element.Elements())
        {
            if (child.Name.LocalName.Equals("li", StringComparison.Ordinal))
            {
                var liPath = $"{path}/li[{liIndex}]";
                liIndex++;
                FlattenElementRecursive(child, liPath, output);
            }
            else
            {
                var name = child.Name.LocalName;
                siblingCounts.TryGetValue(name, out var count);
                siblingCounts[name] = count + 1;

                var childPath = count == 0 ? $"{path}/{name}" : $"{path}/{name}[{count}]";
                FlattenElementRecursive(child, childPath, output);
            }
        }
    }

    private static string? GetNonMetaAttribute(XElement element, string attributeName)
    {
        if (RootMetaAttributes.Contains(attributeName) || DescendantMetaAttributes.Contains(attributeName))
            return null;

        var attr = element.Attributes().FirstOrDefault(a =>
            string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase));
        return TrimOrNull(attr?.Value);
    }

    private static string? CollapseWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static void FilterDocumentMayRequire(XElement root, IReadOnlySet<string> activePackageIds)
    {
        foreach (var el in root.Elements().ToList())
        {
            if (!DefInheritanceResolver.PassesMayRequire(el, activePackageIds))
            {
                el.Remove();
                continue;
            }

            var failing = el.Descendants()
                .Where(d => !DefInheritanceResolver.PassesMayRequire(d, activePackageIds))
                .ToList();

            foreach (var d in failing)
            {
                if (d.Parent is not null)
                    d.Remove();
            }
        }
    }

    private static void ReadOfficialDatabaseRows(
        string dbPath,
        HashSet<string> activePackageIds,
        List<RawDefRow> rawDefs,
        List<DefPatchFileRow> patchFiles)
    {
        using var conn = DefDatabaseSchema.Open(dbPath, readOnly: true);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT key, def_type, def_name, xml_name, parent_name, is_abstract, class_attr,
                       may_require, may_require_any_of, label, mod_package_id, mod_name,
                       source_file, full_file_path, start_line, end_line, raw_xml
                FROM defs;
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var modPkg = reader.GetString(10);
                if (!activePackageIds.Contains(modPkg))
                    continue;

                rawDefs.Add(new RawDefRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetInt32(5) != 0,
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    modPkg,
                    reader.GetString(11),
                    reader.GetString(12),
                    reader.GetString(13),
                    reader.GetInt32(14),
                    reader.GetInt32(15),
                    reader.GetString(16)));
            }
        }

        using (var patchCmd = conn.CreateCommand())
        {
            patchCmd.CommandText = """
                SELECT key, mod_package_id, mod_name, source_file, full_file_path, raw_xml
                FROM def_patches;
                """;

            using var reader = patchCmd.ExecuteReader();
            while (reader.Read())
            {
                var modPkg = reader.GetString(1);
                if (!activePackageIds.Contains(modPkg))
                    continue;

                patchFiles.Add(new DefPatchFileRow(
                    reader.GetString(0),
                    modPkg,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5)));
            }
        }
    }

    private static int CompareByLoadOrder(
        string modA,
        string fileA,
        int lineA,
        string modB,
        string fileB,
        int lineB,
        Dictionary<string, int> loadOrderByPkg)
    {
        var orderA = loadOrderByPkg.TryGetValue(modA, out var oa) ? oa : int.MaxValue;
        var orderB = loadOrderByPkg.TryGetValue(modB, out var ob) ? ob : int.MaxValue;
        var cmp = orderA.CompareTo(orderB);
        if (cmp != 0)
            return cmp;

        cmp = StringComparer.OrdinalIgnoreCase.Compare(fileA, fileB);
        if (cmp != 0)
            return cmp;

        return lineA.CompareTo(lineB);
    }

    private static DefDiffResult ErrorResult(string oldBuildKey, string newBuildKey, string error)
    {
        return new DefDiffResult(
            Ok: false,
            OldBuildKey: oldBuildKey,
            NewBuildKey: newBuildKey,
            TotalAdded: 0,
            TotalRemoved: 0,
            TotalModified: 0,
            TotalXPathImpacts: 0,
            ByDefType: [],
            Changes: [],
            LeftOut: 0,
            Hint: null,
            Error: error);
    }

    private static string? TrimOrNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
