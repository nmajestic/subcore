using System.Xml;
using System.Xml.Linq;

namespace Subcore.Core.Defs;

public static class DefInheritanceResolver
{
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

    private sealed record OriginInfo(string OriginKind, string SourceLabel);

    /// <summary>Builds the raw un-inherited &lt;Defs&gt; XDocument (filtered by MayRequire/MayRequireAnyOf) with each top-level element annotated with its RawDefRow.Key string.</summary>
    public static XDocument BuildRawDefsDocument(
        IReadOnlyList<RawDefRow> rawDefs,
        IReadOnlySet<string> activePackageIds,
        out Dictionary<string, RawDefRow> keyToRow)
    {
        ArgumentNullException.ThrowIfNull(rawDefs);
        ArgumentNullException.ThrowIfNull(activePackageIds);

        keyToRow = new Dictionary<string, RawDefRow>(StringComparer.Ordinal);
        var root = new XElement("Defs");

        foreach (var row in rawDefs)
        {
            XElement el;
            try
            {
                el = XElement.Parse(row.RawXml);
            }
            catch (XmlException)
            {
                continue;
            }

            if (!PassesMayRequire(el, activePackageIds))
                continue;

            FilterDescendantsMayRequire(el, activePackageIds);
            el.AddAnnotation(row.Key);
            keyToRow[row.Key] = row;
            root.Add(el);
        }

        return new XDocument(root);
    }

    /// <summary>Resolves all defs in an in-memory set (ideal for unit tests and validation).</summary>
    public static IReadOnlyList<ResolvedDef> ResolveAll(
        IReadOnlyList<RawDefRow> rawDefs,
        IReadOnlyList<DefPatchFileRow> patchFiles,
        IReadOnlySet<string> activePackageIds,
        IReadOnlySet<string> activeModNames,
        DefResolutionMode mode = DefResolutionMode.AsLoaded,
        IPatchApplicator? patchApplicator = null,
        IReadOnlySet<string>? officialPackageIds = null)
    {
        ArgumentNullException.ThrowIfNull(rawDefs);
        ArgumentNullException.ThrowIfNull(patchFiles);
        ArgumentNullException.ThrowIfNull(activePackageIds);
        ArgumentNullException.ThrowIfNull(activeModNames);

        var activePkgSet = new HashSet<string>(activePackageIds, StringComparer.OrdinalIgnoreCase);
        var rawDoc = BuildRawDefsDocument(rawDefs, activePkgSet, out var keyToRow);
        if (rawDoc.Root is null)
            return [];

        if (mode == DefResolutionMode.Raw)
            return ResolveRawMode(rawDoc.Root, keyToRow);

        var selectedPatches = SelectPatches(patchFiles, activePkgSet, mode, officialPackageIds);
        if (patchApplicator is not null && selectedPatches.Count > 0)
        {
            rawDoc = patchApplicator.ApplyPatches(
                rawDoc,
                selectedPatches,
                activePkgSet,
                activeModNames,
                out _);

            if (rawDoc.Root is null)
                return [];

            FilterDocumentMayRequire(rawDoc.Root, activePkgSet);
        }

        var parentByExactName = new Dictionary<string, (XElement Element, RawDefRow? Row)>(StringComparer.Ordinal);
        var parentByInsensitiveName = new Dictionary<string, (XElement Element, RawDefRow? Row)>(StringComparer.OrdinalIgnoreCase);

        foreach (var el in rawDoc.Root.Elements())
        {
            var xmlName = GetAttributeValue(el, "Name");
            if (string.IsNullOrWhiteSpace(xmlName))
                continue;

            var key = el.Annotation<string>();
            RawDefRow? row = key is not null && keyToRow.TryGetValue(key, out var found) ? found : null;
            parentByExactName[xmlName] = (el, row);
            parentByInsensitiveName[xmlName] = (el, row);
        }

        var results = new List<ResolvedDef>();
        foreach (var el in rawDoc.Root.Elements())
        {
            var resolved = ResolveElement(el, keyToRow, parentByExactName, parentByInsensitiveName);
            results.Add(resolved);
        }

        return results;
    }

    /// <summary>Resolves all defs from a DefDatabaseHandle (reads game defs.db + optional mods-defs.db).</summary>
    public static IReadOnlyList<ResolvedDef> ResolveFromDatabase(
        DefDatabaseHandle handle,
        DefResolutionMode mode = DefResolutionMode.AsLoaded,
        IPatchApplicator? patchApplicator = null,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var relevantSources = includeMods
            ? handle.ActiveSources
            : handle.ActiveSources.Where(s => s.SourceKind is "core" or "dlc").ToList();

        var activePackageIds = new HashSet<string>(
            relevantSources.Select(s => s.ModPackageId),
            StringComparer.OrdinalIgnoreCase);

        var activeModNames = new HashSet<string>(
            relevantSources.Select(s => s.ModName),
            StringComparer.OrdinalIgnoreCase);

        var officialPackageIds = new HashSet<string>(
            relevantSources.Where(s => s.SourceKind is "core" or "dlc").Select(s => s.ModPackageId),
            StringComparer.OrdinalIgnoreCase);

        var rawDefs = new List<RawDefRow>();
        var patchFiles = new List<DefPatchFileRow>();

        if (File.Exists(handle.GameDefsDbPath))
            ReadDatabaseRows(handle.GameDefsDbPath, activePackageIds, rawDefs, patchFiles);

        if (includeMods && !string.IsNullOrWhiteSpace(handle.ModsDefsDbPath) && File.Exists(handle.ModsDefsDbPath))
            ReadDatabaseRows(handle.ModsDefsDbPath, activePackageIds, rawDefs, patchFiles);

        var loadOrderByPkg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < relevantSources.Count; i++)
        {
            loadOrderByPkg[relevantSources[i].ModPackageId] = i;
        }

        rawDefs.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, a.StartLine, b.ModPackageId, b.SourceFile, b.StartLine, loadOrderByPkg));
        patchFiles.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, 0, b.ModPackageId, b.SourceFile, 0, loadOrderByPkg));

        return ResolveAll(
            rawDefs,
            patchFiles,
            activePackageIds,
            activeModNames,
            mode,
            patchApplicator,
            officialPackageIds);
    }

    /// <summary>Resolves a single def by defName (or XmlName) and optional defType from a DefDatabaseHandle.</summary>
    public static ResolvedDef? ResolveSingleFromDatabase(
        DefDatabaseHandle handle,
        string targetName,
        string? defType = null,
        DefResolutionMode mode = DefResolutionMode.AsLoaded,
        IPatchApplicator? patchApplicator = null,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);

        var all = ResolveFromDatabase(handle, mode, patchApplicator, includeMods);

        ResolvedDef? insensitiveMatch = null;
        foreach (var def in all)
        {
            if (defType is not null && !string.Equals(def.DefType, defType, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(def.DefName, targetName, StringComparison.Ordinal) ||
                string.Equals(def.XmlName, targetName, StringComparison.Ordinal))
            {
                return def;
            }

            if (insensitiveMatch is null &&
                (string.Equals(def.DefName, targetName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(def.XmlName, targetName, StringComparison.OrdinalIgnoreCase)))
            {
                insensitiveMatch = def;
            }
        }

        return insensitiveMatch;
    }

    /// <summary>Evaluates RimWorld's MayRequire and MayRequireAnyOf attributes on an element.</summary>
    public static bool PassesMayRequire(XElement element, IReadOnlySet<string> activePackageIds)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(activePackageIds);

        var mayRequire = GetAttributeValue(element, "MayRequire");
        if (!string.IsNullOrWhiteSpace(mayRequire))
        {
            var required = mayRequire.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var req in required)
            {
                if (!ContainsIgnoreCase(activePackageIds, req))
                    return false;
            }
        }

        var mayRequireAnyOf = GetAttributeValue(element, "MayRequireAnyOf");
        if (!string.IsNullOrWhiteSpace(mayRequireAnyOf))
        {
            var options = mayRequireAnyOf.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (options.Length > 0 && !options.Any(opt => ContainsIgnoreCase(activePackageIds, opt)))
                return false;
        }

        return true;
    }

    private static List<ResolvedDef> ResolveRawMode(
        XElement root,
        Dictionary<string, RawDefRow> keyToRow)
    {
        var results = new List<ResolvedDef>();
        foreach (var el in root.Elements())
        {
            var key = el.Annotation<string>();
            RawDefRow? row = key is not null && keyToRow.TryGetValue(key, out var found) ? found : null;

            var defType = row?.DefType ?? el.Name.LocalName;
            var defName = TrimOrNull(el.Element("defName")?.Value) ?? row?.DefName;
            var xmlName = GetAttributeValue(el, "Name") ?? row?.XmlName;
            var parentName = GetAttributeValue(el, "ParentName") ?? row?.ParentName;
            var isAbstract = row?.IsAbstract ?? string.Equals(GetAttributeValue(el, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);
            var classAttr = GetAttributeValue(el, "Class") ?? row?.ClassAttr;
            var modPackageId = row?.ModPackageId ?? "unknown";
            var modName = row?.ModName ?? modPackageId;
            var sourceFile = row?.SourceFile ?? string.Empty;
            var startLine = row?.StartLine ?? 1;
            var endLine = row?.EndLine ?? 1;

            var provenanceMap = new Dictionary<XElement, OriginInfo>(ReferenceEqualityComparer.Instance);
            var selfOrigin = new OriginInfo("self", FormatSelfLabel(modPackageId, sourceFile, startLine));
            var cloned = CloneWithProvenance(el, selfOrigin, provenanceMap, ignorePatchNotes: true);

            var provenance = new List<FieldProvenance>();
            CollectProvenance(cloned, provenanceMap, provenance);

            results.Add(new ResolvedDef(
                key ?? $"{modPackageId}|{sourceFile}|{startLine}|{defType}|{defName ?? xmlName ?? "unknown"}",
                defType,
                defName,
                xmlName,
                parentName,
                isAbstract,
                classAttr,
                modPackageId,
                modName,
                sourceFile,
                startLine,
                endLine,
                [],
                cloned,
                provenance,
                []));
        }

        return results;
    }

    private static ResolvedDef ResolveElement(
        XElement el,
        Dictionary<string, RawDefRow> keyToRow,
        Dictionary<string, (XElement Element, RawDefRow? Row)> parentByExactName,
        Dictionary<string, (XElement Element, RawDefRow? Row)> parentByInsensitiveName)
    {
        var key = el.Annotation<string>();
        RawDefRow? row = key is not null && keyToRow.TryGetValue(key, out var found) ? found : null;
        var patchNote = el.Annotation<AppliedPatchNote>();

        var defType = row?.DefType ?? el.Name.LocalName;
        var defName = TrimOrNull(el.Element("defName")?.Value) ?? row?.DefName;
        var xmlName = GetAttributeValue(el, "Name") ?? row?.XmlName;
        var parentName = GetAttributeValue(el, "ParentName") ?? row?.ParentName;
        var isAbstract = row?.IsAbstract ?? string.Equals(GetAttributeValue(el, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);
        var modPackageId = row?.ModPackageId ?? patchNote?.ModPackageId ?? "unknown";
        var modName = row?.ModName ?? patchNote?.ModName ?? modPackageId;
        var sourceFile = row?.SourceFile ?? patchNote?.SourceFile ?? string.Empty;
        var startLine = row?.StartLine ?? 1;
        var endLine = row?.EndLine ?? 1;

        var warnings = new List<string>();
        var chainNodes = new List<(string Name, XElement Element, RawDefRow? Row)>();

        if (!string.IsNullOrWhiteSpace(parentName) && !IsInheritFalse(el))
        {
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(xmlName))
                visiting.Add(xmlName);

            var currentParentName = parentName;
            while (!string.IsNullOrWhiteSpace(currentParentName))
            {
                if (!visiting.Add(currentParentName))
                {
                    warnings.Add($"Circular ParentName inheritance detected involving '{currentParentName}'.");
                    break;
                }

                if (!TryLookupParent(currentParentName, parentByExactName, parentByInsensitiveName, out var parentEntry))
                {
                    warnings.Add($"ParentName '{currentParentName}' not found.");
                    break;
                }

                chainNodes.Add((currentParentName, parentEntry.Element, parentEntry.Row));

                if (IsInheritFalse(parentEntry.Element))
                    break;

                currentParentName = GetAttributeValue(parentEntry.Element, "ParentName");
            }
        }

        chainNodes.Reverse();
        var inheritanceChain = chainNodes.Select(n => n.Name).ToList();

        var provenanceMap = new Dictionary<XElement, OriginInfo>(ReferenceEqualityComparer.Instance);
        var selfOrigin = new OriginInfo("self", FormatSelfLabel(modPackageId, sourceFile, startLine));

        XElement merged;
        if (chainNodes.Count == 0)
        {
            merged = CloneWithProvenance(el, selfOrigin, provenanceMap, ignorePatchNotes: false);
        }
        else
        {
            var rootParent = chainNodes[0];
            var rootOrigin = new OriginInfo("parent", FormatParentLabel(rootParent.Name, rootParent.Row));
            merged = CloneWithProvenance(rootParent.Element, rootOrigin, provenanceMap, ignorePatchNotes: false);

            for (var i = 1; i < chainNodes.Count; i++)
            {
                var parentLayer = chainNodes[i];
                var layerOrigin = new OriginInfo("parent", FormatParentLabel(parentLayer.Name, parentLayer.Row));
                var layerClone = CloneWithProvenance(parentLayer.Element, layerOrigin, provenanceMap, ignorePatchNotes: false);
                MergeOver(merged, layerClone, provenanceMap);
            }

            var childClone = CloneWithProvenance(el, selfOrigin, provenanceMap, ignorePatchNotes: false);
            MergeOver(merged, childClone, provenanceMap);
        }

        StripMetaAttributes(merged, isRoot: true);

        var classAttr = GetAttributeValue(merged, "Class") ?? row?.ClassAttr;
        var provenance = new List<FieldProvenance>();
        CollectProvenance(merged, provenanceMap, provenance);

        return new ResolvedDef(
            key ?? $"{modPackageId}|{sourceFile}|{startLine}|{defType}|{defName ?? xmlName ?? "unknown"}",
            defType,
            defName,
            xmlName,
            parentName,
            isAbstract,
            classAttr,
            modPackageId,
            modName,
            sourceFile,
            startLine,
            endLine,
            inheritanceChain,
            merged,
            provenance,
            warnings);
    }

    private static void MergeOver(
        XElement target,
        XElement overlay,
        Dictionary<XElement, OriginInfo> provenanceMap)
    {
        foreach (var attr in overlay.Attributes())
        {
            if (RootMetaAttributes.Contains(attr.Name.LocalName))
                continue;

            var existing = target.Attributes().FirstOrDefault(a =>
                string.Equals(a.Name.LocalName, attr.Name.LocalName, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                existing.Value = attr.Value;
            else
                target.SetAttributeValue(attr.Name, attr.Value);
        }

        var overlayChildren = overlay.Elements().ToList();
        var targetIsList = target.Elements().Any(e => e.Name.LocalName.Equals("li", StringComparison.Ordinal));
        var overlayIsList = overlayChildren.Any(e => e.Name.LocalName.Equals("li", StringComparison.Ordinal));
        var overlayHasNonList = overlayChildren.Any(e => !e.Name.LocalName.Equals("li", StringComparison.Ordinal));

        if ((targetIsList || overlayIsList) && !overlayHasNonList)
        {
            foreach (var li in overlayChildren)
            {
                target.Add(li);
            }

            return;
        }

        foreach (var c in overlayChildren)
        {
            var pMatch = target.Elements().FirstOrDefault(e =>
                e.Name.LocalName.Equals(c.Name.LocalName, StringComparison.Ordinal));

            if (pMatch is null)
            {
                target.Add(c);
                continue;
            }

            if (IsInheritFalse(c))
            {
                pMatch.ReplaceWith(c);
                continue;
            }

            if (pMatch.HasElements && c.HasElements)
            {
                MergeOver(pMatch, c, provenanceMap);
                continue;
            }

            pMatch.ReplaceWith(c);
        }
    }

    private static XElement CloneWithProvenance(
        XElement source,
        OriginInfo baseOrigin,
        Dictionary<XElement, OriginInfo> provenanceMap,
        bool ignorePatchNotes)
    {
        var clone = new XElement(source.Name);
        foreach (var attr in source.Attributes())
        {
            clone.SetAttributeValue(attr.Name, attr.Value);
        }

        var origin = baseOrigin;
        if (!ignorePatchNotes)
        {
            var note = source.Annotation<AppliedPatchNote>();
            if (note is not null)
                origin = new OriginInfo("patch", $"patch {note.ModName} ({note.SourceFile} op #{note.OperationIndex})");
        }

        provenanceMap[clone] = origin;

        foreach (var node in source.Nodes())
        {
            if (node is XElement childEl)
                clone.Add(CloneWithProvenance(childEl, origin, provenanceMap, ignorePatchNotes));
            else if (node is XText textNode)
                clone.Add(new XText(textNode.Value));
        }

        return clone;
    }

    private static void StripMetaAttributes(XElement element, bool isRoot)
    {
        var metaSet = isRoot ? RootMetaAttributes : DescendantMetaAttributes;
        foreach (var attr in element.Attributes().Where(a => metaSet.Contains(a.Name.LocalName)).ToList())
        {
            attr.Remove();
        }

        foreach (var child in element.Elements())
        {
            StripMetaAttributes(child, isRoot: false);
        }
    }

    private static void CollectProvenance(
        XElement root,
        Dictionary<XElement, OriginInfo> provenanceMap,
        List<FieldProvenance> output)
    {
        foreach (var child in root.Elements())
        {
            CollectProvenanceRecursive(child, child.Name.LocalName, provenanceMap, output);
        }
    }

    private static void CollectProvenanceRecursive(
        XElement element,
        string path,
        Dictionary<XElement, OriginInfo> provenanceMap,
        List<FieldProvenance> output)
    {
        if (!element.HasElements)
        {
            var origin = provenanceMap.TryGetValue(element, out var found)
                ? found
                : new OriginInfo("self", "self");

            output.Add(new FieldProvenance(
                path,
                origin.OriginKind,
                origin.SourceLabel,
                FormatValuePreview(element)));
            return;
        }

        var liIndex = 0;
        foreach (var child in element.Elements())
        {
            if (child.Name.LocalName.Equals("li", StringComparison.Ordinal))
            {
                var liPath = $"{path}[{liIndex}]";
                liIndex++;

                if (child.HasElements)
                {
                    var liOrigin = provenanceMap.TryGetValue(child, out var found)
                        ? found
                        : new OriginInfo("self", "self");

                    output.Add(new FieldProvenance(
                        liPath,
                        liOrigin.OriginKind,
                        liOrigin.SourceLabel,
                        FormatValuePreview(child)));

                    foreach (var grandChild in child.Elements())
                    {
                        CollectProvenanceRecursive(grandChild, $"{liPath}/{grandChild.Name.LocalName}", provenanceMap, output);
                    }
                }
                else
                {
                    CollectProvenanceRecursive(child, liPath, provenanceMap, output);
                }
            }
            else
            {
                CollectProvenanceRecursive(child, $"{path}/{child.Name.LocalName}", provenanceMap, output);
            }
        }
    }

    private static string? FormatValuePreview(XElement element)
    {
        if (!element.HasElements)
        {
            var text = element.Value.Trim();
            if (!string.IsNullOrEmpty(text))
                return TruncatePreview(text);

            var classAttr = GetAttributeValue(element, "Class");
            return string.IsNullOrWhiteSpace(classAttr) ? null : $"[{classAttr}]";
        }

        var containerClass = GetAttributeValue(element, "Class");
        if (!string.IsNullOrWhiteSpace(containerClass))
            return $"[{containerClass}]";

        return null;
    }

    private static string TruncatePreview(string value)
    {
        var collapsed = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 80 ? collapsed : $"{collapsed[..77]}...";
    }

    private static List<DefPatchFileRow> SelectPatches(
        IReadOnlyList<DefPatchFileRow> patchFiles,
        HashSet<string> activePkgSet,
        DefResolutionMode mode,
        IReadOnlySet<string>? officialPackageIds)
    {
        var selected = new List<DefPatchFileRow>();
        foreach (var patch in patchFiles)
        {
            if (!activePkgSet.Contains(patch.ModPackageId))
                continue;

            if (mode == DefResolutionMode.AsWritten && !IsOfficialPackage(patch.ModPackageId, officialPackageIds))
                continue;

            selected.Add(patch);
        }

        return selected;
    }

    private static bool IsOfficialPackage(string packageId, IReadOnlySet<string>? officialPackageIds)
    {
        if (officialPackageIds is not null)
            return ContainsIgnoreCase(officialPackageIds, packageId);

        return string.Equals(packageId, "ludeon.rimworld", StringComparison.OrdinalIgnoreCase) ||
               packageId.StartsWith("ludeon.rimworld.", StringComparison.OrdinalIgnoreCase);
    }

    private static void FilterDocumentMayRequire(XElement root, IReadOnlySet<string> activePackageIds)
    {
        foreach (var el in root.Elements().ToList())
        {
            if (!PassesMayRequire(el, activePackageIds))
            {
                el.Remove();
                continue;
            }

            FilterDescendantsMayRequire(el, activePackageIds);
        }
    }

    private static void FilterDescendantsMayRequire(XElement element, IReadOnlySet<string> activePackageIds)
    {
        var failing = element.Descendants()
            .Where(d => !PassesMayRequire(d, activePackageIds))
            .ToList();

        foreach (var d in failing)
        {
            if (d.Parent is not null)
                d.Remove();
        }
    }

    private static bool TryLookupParent(
        string parentName,
        Dictionary<string, (XElement Element, RawDefRow? Row)> exact,
        Dictionary<string, (XElement Element, RawDefRow? Row)> insensitive,
        out (XElement Element, RawDefRow? Row) entry)
    {
        return exact.TryGetValue(parentName, out entry) ||
               insensitive.TryGetValue(parentName, out entry);
    }

    private static bool IsInheritFalse(XElement element)
    {
        return string.Equals(GetAttributeValue(element, "Inherit"), "false", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetAttributeValue(XElement element, string attributeName)
    {
        var attr = element.Attributes().FirstOrDefault(a =>
            string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase));
        return TrimOrNull(attr?.Value);
    }

    private static bool ContainsIgnoreCase(IReadOnlySet<string> set, string value)
    {
        if (set.Contains(value))
            return true;

        foreach (var item in set)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string FormatSelfLabel(string modPackageId, string sourceFile, int startLine)
    {
        return string.IsNullOrWhiteSpace(sourceFile)
            ? $"self ({modPackageId})"
            : $"self ({modPackageId} {sourceFile}:{startLine})";
    }

    private static string FormatParentLabel(string parentName, RawDefRow? parentRow)
    {
        if (parentRow is null)
            return $"parent {parentName}";

        return string.IsNullOrWhiteSpace(parentRow.SourceFile)
            ? $"parent {parentName} ({parentRow.ModPackageId})"
            : $"parent {parentName} ({parentRow.ModPackageId} {parentRow.SourceFile}:{parentRow.StartLine})";
    }

    private static string? TrimOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Trim();
    }

    private static void ReadDatabaseRows(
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

        cmp = string.Compare(fileA, fileB, StringComparison.OrdinalIgnoreCase);
        if (cmp != 0)
            return cmp;

        return lineA.CompareTo(lineB);
    }
}
