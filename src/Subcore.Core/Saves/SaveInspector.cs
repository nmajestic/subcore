using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using Subcore.Core.Defs;
using Subcore.Core.LoadOrder;

namespace Subcore.Core.Saves;

/// <summary>
/// Streaming RimWorld <c>.rws</c> save-file forensic inspector powered by <see cref="XmlReader"/>.
/// Never loads whole save files into memory and bounds default output to under 4 KB.
/// </summary>
public static class SaveInspector
{
    private const int MaxLeafTextChars = 256;

    private static readonly JsonSerializerOptions BudgetJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly HashSet<string> DefReferenceElements = new(StringComparer.Ordinal)
    {
        "def",
        "stuff",
        "kindDef",
    };

    private static readonly HashSet<string> RefListContainers = new(StringComparer.Ordinal)
    {
        "ownedPawns",
        "pawns",
        "pawnsAlive",
        "pawnsDead",
        "things",
        "allFactions",
        "crossRefs",
        "refs",
        "targets",
        "assignedPawns",
        "colonists",
    };

    private static readonly HashSet<string> NonThingIdAncestors = new(StringComparer.Ordinal)
    {
        "ideos",
        "quests",
        "bills",
        "jobs",
        "playLog",
        "battleLog",
        "tales",
        "records",
        "archive",
        "letterStack",
        "history",
    };

    private static readonly HashSet<string> NonRefLeafElements = new(StringComparer.Ordinal)
    {
        "id",
        "loadID",
        "uniqueLoadID",
        "def",
        "stuff",
        "kindDef",
        "name",
        "label",
        "nick",
        "first",
        "last",
        "description",
        "text",
        "title",
    };

    private static readonly HashSet<string> GenericModTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "rimworld",
        "ludeon",
        "core",
        "mod",
        "mods",
        "the",
        "and",
        "for",
        "with",
        "from",
        "author",
        "steam",
    };

    private sealed class StackFrame(
        string name,
        string? classAttr,
        bool isNullAttr,
        string? polyCategory,
        string? polyContextPath)
    {
        public string Name { get; } = name;

        public string? ClassAttr { get; } = classAttr;

        public bool IsNullAttr { get; } = isNullAttr;

        public string? PolyCategory { get; } = polyCategory;

        public string? PolyContextPath { get; } = polyContextPath;

        public string? ChildDefName { get; set; }

        public bool HasChildElement { get; set; }
    }

    private sealed class CountedOccurrence(string firstPath)
    {
        public int Count { get; set; } = 1;

        public string FirstPath { get; } = firstPath;
    }

    private sealed class PolyNodeAggregate(string className, string category, string firstPath)
    {
        public string ClassName { get; } = className;

        public string Category { get; } = category;

        public string FirstPath { get; } = firstPath;

        public int Count { get; set; }

        public HashSet<string> AssociatedDefs { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Streams only the <c>&lt;savegame&gt;&lt;meta&gt;</c> header from a <c>.rws</c> file
    /// and stops reading immediately after <c>&lt;/meta&gt;</c>.
    /// </summary>
    public static SaveMetadata ReadMetadata(string savePath)
    {
        var fullPath = ValidateSavePath(savePath);
        var fileSize = new FileInfo(fullPath).Length;

        string? gameVersion = null;
        var modIds = new List<string>();
        var modNames = new List<string>();
        var modSteamIds = new List<string>();

        using var stream = OpenReadStream(fullPath);
        using var reader = CreateSecureReader(stream);

        try
        {
            var stack = new List<string>(8);
            var text = new StringBuilder(64);
            var textTooLong = false;
            var sawRoot = false;

            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (!sawRoot)
                        {
                            sawRoot = true;
                            if (!string.Equals(reader.LocalName, "savegame", StringComparison.Ordinal))
                            {
                                throw new SubcoreException(
                                    $"'{fullPath}' is not a RimWorld save file (expected root <savegame>, found <{reader.LocalName}>).");
                            }
                        }

                        var isEmpty = reader.IsEmptyElement;
                        stack.Add(reader.LocalName);
                        text.Clear();
                        textTooLong = false;

                        if (isEmpty)
                        {
                            if (stack.Count == 2 && stack[1] == "meta")
                                goto Done;
                            stack.RemoveAt(stack.Count - 1);
                        }

                        break;

                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        AppendBounded(text, reader.Value, ref textTooLong);
                        break;

                    case XmlNodeType.EndElement:
                        if (stack.Count == 3 && stack[1] == "meta" && stack[2] == "gameVersion" && !textTooLong)
                        {
                            var val = text.ToString().Trim();
                            if (val.Length > 0)
                                gameVersion = val;
                        }
                        else if (stack.Count == 4 && stack[1] == "meta" && stack[3] == "li" && !textTooLong)
                        {
                            var val = text.ToString().Trim();
                            switch (stack[2])
                            {
                                case "modIds":
                                    modIds.Add(val);
                                    break;
                                case "modNames":
                                    modNames.Add(val);
                                    break;
                                case "modSteamIds":
                                    modSteamIds.Add(val);
                                    break;
                            }
                        }

                        var closingMeta = stack.Count == 2 && stack[1] == "meta";
                        if (stack.Count > 0)
                            stack.RemoveAt(stack.Count - 1);
                        text.Clear();
                        textTooLong = false;

                        if (closingMeta)
                            goto Done;
                        break;
                }
            }

            if (!sawRoot)
                throw new SubcoreException($"Save file '{fullPath}' is empty or contains no XML elements.");
        }
        catch (XmlException ex)
        {
            throw MapXmlException(fullPath, ex);
        }

    Done:
        var mods = BuildModEntries(modIds, modNames, modSteamIds);
        return new SaveMetadata(fullPath, fileSize, gameVersion, mods);
    }

    /// <summary>
    /// Performs a single-pass streaming forensic inspection of a RimWorld <c>.rws</c> save file.
    /// </summary>
    public static SaveInspectionReport Inspect(string savePath, SaveInspectOptions? options = null)
    {
        options ??= new SaveInspectOptions();
        var limit = options.Limit > 0 ? options.Limit : SaveInspectOptions.DefaultLimit;
        var fullPath = ValidateSavePath(savePath);
        var fileSize = new FileInfo(fullPath).Length;

        string? gameVersion = null;
        var modIds = new List<string>();
        var modNames = new List<string>();
        var modSteamIds = new List<string>();

        var defRefs = new Dictionary<string, CountedOccurrence>(StringComparer.Ordinal);
        var definedIds = new HashSet<string>(StringComparer.Ordinal);
        var referencedIds = new Dictionary<string, CountedOccurrence>(StringComparer.Ordinal);
        var nullListRefs = new Dictionary<string, CountedOccurrence>(StringComparer.Ordinal);
        var polyNodes = new Dictionary<(string ClassName, string Category), PolyNodeAggregate>();
        var nullPolyNodes = new Dictionary<(string Category, string ContextPath), int>();

        using (var stream = OpenReadStream(fullPath))
        using (var reader = CreateSecureReader(stream))
        {
            try
            {
                StreamParseSave(
                    fullPath,
                    reader,
                    ref gameVersion,
                    modIds,
                    modNames,
                    modSteamIds,
                    defRefs,
                    definedIds,
                    referencedIds,
                    nullListRefs,
                    polyNodes,
                    nullPolyNodes);
            }
            catch (XmlException ex)
            {
                throw MapXmlException(fullPath, ex);
            }
        }

        var allMods = BuildModEntries(modIds, modNames, modSteamIds);
        var warnings = new List<string>();

        // Resolve installed mods, known defs, and def ownership if available.
        var (installedMods, knownDefs, defOwners) = ResolveExternalCatalogs(options, allMods, warnings);

        // 1. Missing local mods
        var missingLocalMods = new List<string>();
        var missingModEntries = new List<SaveModEntry>();
        if (installedMods is not null)
        {
            foreach (var mod in allMods)
            {
                var normalized = ModRules.NormalizeId(mod.PackageId);
                if (!installedMods.Contains(mod.PackageId) && !installedMods.Contains(normalized))
                {
                    missingLocalMods.Add(mod.PackageId);
                    missingModEntries.Add(mod);
                }
            }
        }

        // 2. Missing defs
        var missingDefs = new List<MissingDefEntry>();
        var missingDefSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (knownDefs is not null)
        {
            foreach (var (defName, occ) in defRefs.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (!knownDefs.Contains(defName))
                {
                    defOwners.TryGetValue(defName, out var expectedMod);
                    missingDefs.Add(new MissingDefEntry(defName, occ.Count, occ.FirstPath, expectedMod));
                    missingDefSet.Add(defName);
                }
            }
        }

        // 3. Broken Scribe cross-references
        var brokenScribeRefs = new List<BrokenScribeRefEntry>();
        foreach (var (refId, occ) in referencedIds.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (IsMalformedOrNullRef(refId))
            {
                brokenScribeRefs.Add(new BrokenScribeRefEntry(refId, "null_ref", occ.Count, occ.FirstPath));
            }
            else if (!definedIds.Contains(refId))
            {
                brokenScribeRefs.Add(new BrokenScribeRefEntry(refId, "dangling_ref", occ.Count, occ.FirstPath));
            }
        }

        foreach (var (pathKey, occ) in nullListRefs.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            brokenScribeRefs.Add(new BrokenScribeRefEntry("null", "null_ref", occ.Count, pathKey));
        }

        // 4. Orphaned polymorphic nodes (comps, hediffs, mapComponents, gameComponents, worldComponents)
        var orphanedNodes = DetectOrphanedNodes(
            allMods,
            missingModEntries,
            missingDefSet,
            options.KnownClasses,
            polyNodes,
            nullPolyNodes);

        // 5. Optional --mod filter
        var modFilteredCount = 0;
        var modsForReport = allMods;
        string? normalizedFilter = null;
        if (!string.IsNullOrWhiteSpace(options.ModFilter))
        {
            normalizedFilter = ModRules.NormalizeId(options.ModFilter);
            var matchedMod = allMods.FirstOrDefault(m =>
                ModRules.NormalizeId(m.PackageId).Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase)
                || m.Name.Equals(options.ModFilter.Trim(), StringComparison.OrdinalIgnoreCase));

            if (matchedMod is null)
                warnings.Add($"Mod '{options.ModFilter}' is not listed in the save header.");

            var filterTokens = BuildModMatchTokens(normalizedFilter, matchedMod?.Name);

            modsForReport = matchedMod is not null ? [matchedMod] : [];

            var beforeMissingMods = missingLocalMods.Count;
            missingLocalMods = missingLocalMods
                .Where(id => ModRules.NormalizeId(id).Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
            modFilteredCount += beforeMissingMods - missingLocalMods.Count;

            var beforeMissingDefs = missingDefs.Count;
            missingDefs = missingDefs
                .Where(d => MatchesModFilter(normalizedFilter, filterTokens, d.ExpectedMod, d.DefName, d.ContextPath))
                .ToList();
            modFilteredCount += beforeMissingDefs - missingDefs.Count;

            var beforeOrphans = orphanedNodes.Count;
            orphanedNodes = orphanedNodes
                .Where(o => MatchesModFilter(normalizedFilter, filterTokens, o.SuspectedMod, o.ClassName, o.ContextPath))
                .ToList();
            modFilteredCount += beforeOrphans - orphanedNodes.Count;

            var beforeBrokenRefs = brokenScribeRefs.Count;
            brokenScribeRefs = brokenScribeRefs
                .Where(r => MatchesModFilter(normalizedFilter, filterTokens, null, r.RefId, r.ContextPath))
                .ToList();
            modFilteredCount += beforeBrokenRefs - brokenScribeRefs.Count;
        }

        // 6. Apply per-list limits and byte-budget trimming to guarantee < 4 KB default JSON output
        var hasAnyProblem = missingLocalMods.Count > 0
            || missingDefs.Count > 0
            || brokenScribeRefs.Count > 0
            || orphanedNodes.Count > 0;

        return BuildBoundedReport(
            ok: !hasAnyProblem,
            savePath: fullPath,
            fileSizeBytes: fileSize,
            gameVersion: gameVersion,
            totalModCount: allMods.Count,
            mods: modsForReport,
            missingLocalMods: missingLocalMods,
            missingDefs: missingDefs,
            brokenScribeRefs: brokenScribeRefs,
            orphanedNodes: orphanedNodes,
            modFilteredCount: modFilteredCount,
            warnings: warnings,
            modFilter: normalizedFilter,
            limit: limit,
            maxJsonBytes: options.MaxJsonBytes);
    }

    /// <summary>Formats a compact human-readable summary of a <see cref="SaveInspectionReport"/>.</summary>
    public static string FormatReport(SaveInspectionReport report)
    {
        var sb = new StringBuilder();
        var status = report.Ok ? "OK" : "ISSUES";
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"Save [{status}]: {Path.GetFileName(report.SavePath)} ({FormatSize(report.FileSizeBytes)}, version={report.GameVersion ?? "unknown"}, mods={report.TotalModCount})");

        if (report.ModFilter is not null)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Mod filter: {report.ModFilter} (filtered out {report.ModFilteredCount} other issue(s))");

        if (report.MissingLocalMods.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Missing local mods ({report.MissingLocalMods.Count + report.LeftOut.MissingLocalMods}):");
            foreach (var mod in report.MissingLocalMods)
                sb.AppendLine($"  - {mod}");
        }

        if (report.MissingDefs.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Missing defs ({report.MissingDefs.Count + report.LeftOut.MissingDefs}):");
            foreach (var def in report.MissingDefs)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {def.DefName} ({def.Occurrences}x){(def.ContextPath is null ? "" : $" at {def.ContextPath}")}");
        }

        if (report.BrokenScribeRefs.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Broken Scribe refs ({report.BrokenScribeRefs.Count + report.LeftOut.BrokenScribeRefs}):");
            foreach (var r in report.BrokenScribeRefs)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {r.RefId} [{r.Kind}] ({r.Occurrences}x){(r.ContextPath is null ? "" : $" at {r.ContextPath}")}");
        }

        if (report.OrphanedNodes.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Orphaned nodes ({report.OrphanedNodes.Count + report.LeftOut.OrphanedNodes}):");
            foreach (var o in report.OrphanedNodes)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {o.ClassName} [{o.Category}] ({o.Occurrences}x){(o.SuspectedMod is null ? "" : $" mod={o.SuspectedMod}")}");
        }

        if (report.Warnings.Count > 0)
        {
            sb.AppendLine("Warnings:");
            foreach (var w in report.Warnings)
                sb.AppendLine($"  - {w}");
        }

        if (report.Truncated)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"Truncated: {report.LeftOut.Total} item(s) omitted (mods={report.LeftOut.Mods}, missing_mods={report.LeftOut.MissingLocalMods}, missing_defs={report.LeftOut.MissingDefs}, broken_refs={report.LeftOut.BrokenScribeRefs}, orphaned={report.LeftOut.OrphanedNodes}).");
        }

        return sb.ToString().TrimEnd();
    }

    private static void StreamParseSave(
        string fullPath,
        XmlReader reader,
        ref string? gameVersion,
        List<string> modIds,
        List<string> modNames,
        List<string> modSteamIds,
        Dictionary<string, CountedOccurrence> defRefs,
        HashSet<string> definedIds,
        Dictionary<string, CountedOccurrence> referencedIds,
        Dictionary<string, CountedOccurrence> nullListRefs,
        Dictionary<(string ClassName, string Category), PolyNodeAggregate> polyNodes,
        Dictionary<(string Category, string ContextPath), int> nullPolyNodes)
    {
        var stack = new List<StackFrame>(24);
        var text = new StringBuilder(128);
        var textTooLong = false;
        var sawRoot = false;

        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    {
                        var localName = reader.LocalName;
                        if (!sawRoot)
                        {
                            sawRoot = true;
                            if (!string.Equals(localName, "savegame", StringComparison.Ordinal))
                            {
                                throw new SubcoreException(
                                    $"'{fullPath}' is not a RimWorld save file (expected root <savegame>, found <{localName}>).");
                            }
                        }

                        if (stack.Count > 0)
                            stack[^1].HasChildElement = true;

                        var isEmpty = reader.IsEmptyElement;
                        var classAttr = reader.GetAttribute("Class")?.Trim();
                        var isNullAttr = string.Equals(reader.GetAttribute("IsNull")?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

                        string? polyCategory = null;
                        string? polyContextPath = null;
                        if (IsInsideGame(stack) && localName == "li")
                        {
                            polyCategory = ClassifyPolyContainer(stack);
                            if (polyCategory is not null)
                                polyContextPath = BuildCompactPath(stack, localName);
                        }

                        var frame = new StackFrame(localName, classAttr, isNullAttr, polyCategory, polyContextPath);
                        stack.Add(frame);
                        text.Clear();
                        textTooLong = false;

                        if (isEmpty)
                        {
                            HandleEmptyElement(stack, frame, nullListRefs, polyNodes, nullPolyNodes);
                            stack.RemoveAt(stack.Count - 1);
                        }

                        break;
                    }

                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                    AppendBounded(text, reader.Value, ref textTooLong);
                    break;

                case XmlNodeType.EndElement:
                    {
                        if (stack.Count == 0)
                            break;

                        var frame = stack[^1];
                        var leafText = !frame.HasChildElement && !textTooLong ? text.ToString().Trim() : null;

                        HandleEndElement(
                            stack,
                            frame,
                            leafText,
                            ref gameVersion,
                            modIds,
                            modNames,
                            modSteamIds,
                            defRefs,
                            definedIds,
                            referencedIds,
                            nullListRefs,
                            polyNodes,
                            nullPolyNodes);

                        stack.RemoveAt(stack.Count - 1);
                        text.Clear();
                        textTooLong = false;
                        break;
                    }
            }
        }

        if (!sawRoot)
            throw new SubcoreException($"Save file '{fullPath}' is empty or contains no XML elements.");
    }

    private static void HandleEmptyElement(
        List<StackFrame> stack,
        StackFrame frame,
        Dictionary<string, CountedOccurrence> nullListRefs,
        Dictionary<(string ClassName, string Category), PolyNodeAggregate> polyNodes,
        Dictionary<(string Category, string ContextPath), int> nullPolyNodes)
    {
        if (!IsInsideGame(stack))
            return;

        if (frame.PolyCategory is not null)
        {
            RecordPolyNode(frame, polyNodes, nullPolyNodes);
            return;
        }

        if (frame.IsNullAttr && frame.Name == "li" && stack.Count >= 2 && RefListContainers.Contains(stack[^2].Name))
        {
            var path = BuildCompactPath(stack, includeTop: true);
            IncrementCount(nullListRefs, path, path);
        }
    }

    private static void HandleEndElement(
        List<StackFrame> stack,
        StackFrame frame,
        string? leafText,
        ref string? gameVersion,
        List<string> modIds,
        List<string> modNames,
        List<string> modSteamIds,
        Dictionary<string, CountedOccurrence> defRefs,
        HashSet<string> definedIds,
        Dictionary<string, CountedOccurrence> referencedIds,
        Dictionary<string, CountedOccurrence> nullListRefs,
        Dictionary<(string ClassName, string Category), PolyNodeAggregate> polyNodes,
        Dictionary<(string Category, string ContextPath), int> nullPolyNodes)
    {
        // Header metadata (<savegame><meta>...)
        if (stack.Count == 3 && stack[1].Name == "meta" && frame.Name == "gameVersion")
        {
            if (!string.IsNullOrEmpty(leafText))
                gameVersion = leafText;
            return;
        }

        if (stack.Count == 4 && stack[1].Name == "meta" && frame.Name == "li")
        {
            var val = leafText ?? string.Empty;
            switch (stack[2].Name)
            {
                case "modIds":
                    modIds.Add(val);
                    break;
                case "modNames":
                    modNames.Add(val);
                    break;
                case "modSteamIds":
                    modSteamIds.Add(val);
                    break;
            }

            return;
        }

        if (!IsInsideGame(stack))
            return;

        // Polymorphic node closing (comp / hediff / mapComponent / gameComponent / worldComponent)
        if (frame.PolyCategory is not null)
            RecordPolyNode(frame, polyNodes, nullPolyNodes);

        if (string.IsNullOrEmpty(leafText))
        {
            if (frame.IsNullAttr && frame.Name == "li" && stack.Count >= 2 && RefListContainers.Contains(stack[^2].Name))
            {
                var path = BuildCompactPath(stack, includeTop: true);
                IncrementCount(nullListRefs, path, path);
            }

            return;
        }

        // Def references (<def>, <stuff>, <kindDef>)
        if (DefReferenceElements.Contains(frame.Name))
        {
            if (!leafText.Equals("null", StringComparison.OrdinalIgnoreCase)
                && !leafText.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                var path = BuildCompactPath(stack, includeTop: true);
                IncrementCount(defRefs, leafText, path);

                if (frame.Name == "def" && stack.Count >= 2 && stack[^2].PolyCategory is not null)
                    stack[^2].ChildDefName ??= leafText;
            }

            return;
        }

        // Defined Scribe IDs (<id>, <loadID>, <uniqueLoadID>)
        if (frame.Name == "id")
        {
            RecordDefinedId(stack, leafText, definedIds);
            return;
        }

        if (frame.Name == "loadID")
        {
            RecordDefinedLoadId(stack, leafText, definedIds);
            return;
        }

        if (frame.Name == "uniqueLoadID")
        {
            definedIds.Add(leafText);
            return;
        }

        // Reference list null entries (e.g., <ownedPawns><li>null</li></ownedPawns>)
        if (frame.Name == "li"
            && leafText.Equals("null", StringComparison.OrdinalIgnoreCase)
            && stack.Count >= 2
            && RefListContainers.Contains(stack[^2].Name))
        {
            var path = BuildCompactPath(stack, includeTop: true);
            IncrementCount(nullListRefs, path, path);
            return;
        }

        // Cross-references: Thing_*, Pawn_*, Faction_*
        if (!NonRefLeafElements.Contains(frame.Name) && IsScribeReferenceToken(leafText))
        {
            var path = BuildCompactPath(stack, includeTop: true);
            IncrementCount(referencedIds, leafText, path);
        }
    }

    private static void RecordPolyNode(
        StackFrame frame,
        Dictionary<(string ClassName, string Category), PolyNodeAggregate> polyNodes,
        Dictionary<(string Category, string ContextPath), int> nullPolyNodes)
    {
        var category = frame.PolyCategory!;
        var contextPath = frame.PolyContextPath ?? category;

        if (frame.IsNullAttr || (frame.ClassAttr is not null && frame.ClassAttr.Length == 0))
        {
            var nullKey = (category, contextPath);
            nullPolyNodes[nullKey] = nullPolyNodes.GetValueOrDefault(nullKey) + 1;
            return;
        }

        if (string.IsNullOrWhiteSpace(frame.ClassAttr))
            return;

        var key = (frame.ClassAttr, category);
        if (!polyNodes.TryGetValue(key, out var aggregate))
        {
            aggregate = new PolyNodeAggregate(frame.ClassAttr, category, contextPath);
            polyNodes[key] = aggregate;
        }

        aggregate.Count++;
        if (!string.IsNullOrEmpty(frame.ChildDefName))
            aggregate.AssociatedDefs.Add(frame.ChildDefName);
    }

    private static void RecordDefinedId(List<StackFrame> stack, string value, HashSet<string> definedIds)
    {
        if (value.StartsWith("Thing_", StringComparison.Ordinal)
            || value.StartsWith("Pawn_", StringComparison.Ordinal)
            || value.StartsWith("Faction_", StringComparison.Ordinal))
        {
            definedIds.Add(value);
            return;
        }

        var insideFaction = false;
        for (var i = stack.Count - 2; i >= 1; i--)
        {
            var name = stack[i].Name;
            if (NonThingIdAncestors.Contains(name))
                return;
            if (name is "allFactions" or "factions" or "factionManager")
                insideFaction = true;
        }

        if (insideFaction)
        {
            definedIds.Add("Faction_" + value);
            return;
        }

        definedIds.Add("Thing_" + value);
        definedIds.Add("Pawn_" + value);
    }

    private static void RecordDefinedLoadId(List<StackFrame> stack, string value, HashSet<string> definedIds)
    {
        if (value.StartsWith("Thing_", StringComparison.Ordinal)
            || value.StartsWith("Pawn_", StringComparison.Ordinal)
            || value.StartsWith("Faction_", StringComparison.Ordinal))
        {
            definedIds.Add(value);
            return;
        }

        for (var i = stack.Count - 2; i >= 1; i--)
        {
            var name = stack[i].Name;
            if (name is "allFactions" or "factions" or "factionManager")
            {
                definedIds.Add("Faction_" + value);
                return;
            }

            if (name is "relations" or "hediffs" or "lords" or "quests" or "ideos")
                break;

            if (name is "thing" or "things" or "pawnsAlive" or "pawnsDead" or "pawns")
            {
                definedIds.Add("Thing_" + value);
                definedIds.Add("Pawn_" + value);
                return;
            }
        }
    }

    private static List<OrphanedNodeEntry> DetectOrphanedNodes(
        IReadOnlyList<SaveModEntry> allMods,
        IReadOnlyList<SaveModEntry> missingModEntries,
        HashSet<string> missingDefSet,
        IReadOnlySet<string>? knownClasses,
        Dictionary<(string ClassName, string Category), PolyNodeAggregate> polyNodes,
        Dictionary<(string Category, string ContextPath), int> nullPolyNodes)
    {
        var results = new List<OrphanedNodeEntry>();
        var onlyOfficialMods = allMods.Count > 0
            && allMods.All(m => m.PackageId.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase));

        var missingModTokens = missingModEntries
            .Select(m => (Mod: m, Tokens: BuildModMatchTokens(ModRules.NormalizeId(m.PackageId), m.Name)))
            .ToList();

        foreach (var ((category, contextPath), count) in nullPolyNodes
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key.Category, StringComparer.Ordinal))
        {
            results.Add(new OrphanedNodeEntry("<null>", category, count, contextPath, SuspectedMod: null));
        }

        foreach (var agg in polyNodes.Values
            .OrderByDescending(a => a.Count)
            .ThenBy(a => a.ClassName, StringComparer.Ordinal))
        {
            var suspectedMod = MatchMissingMod(agg.ClassName, missingModTokens);
            var isOrphan = false;

            if (agg.ClassName.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                isOrphan = true;
            }
            else if (knownClasses is not null)
            {
                isOrphan = !knownClasses.Contains(agg.ClassName);
            }
            else
            {
                if (suspectedMod is not null)
                    isOrphan = true;
                else if (agg.AssociatedDefs.Any(missingDefSet.Contains))
                    isOrphan = true;
                else if (onlyOfficialMods && !IsVanillaClassName(agg.ClassName))
                    isOrphan = true;
            }

            if (isOrphan)
            {
                results.Add(new OrphanedNodeEntry(
                    agg.ClassName,
                    agg.Category,
                    agg.Count,
                    agg.FirstPath,
                    suspectedMod));
            }
        }

        return results;
    }

    private static (IReadOnlySet<string>? InstalledMods, IReadOnlySet<string>? KnownDefs, Dictionary<string, string> DefOwners)
        ResolveExternalCatalogs(
            SaveInspectOptions options,
            IReadOnlyList<SaveModEntry> saveMods,
            List<string> warnings)
    {
        var defOwners = options.DefOwners is not null
            ? new Dictionary<string, string>(options.DefOwners, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        IReadOnlySet<string>? installedMods = options.InstalledMods;
        IReadOnlySet<string>? knownDefs = options.KnownDefs;

        if ((installedMods is null || knownDefs is null) && !string.IsNullOrWhiteSpace(options.GameDir))
        {
            try
            {
                var catalog = ModCatalog.Load(options.GameDir);
                if (installedMods is null)
                {
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var mod in catalog.Mods)
                    {
                        set.Add(mod.PackageId);
                        set.Add(mod.ActiveId);
                    }

                    installedMods = set;
                }

                if (knownDefs is null)
                {
                    var scanned = ScanCatalogDefNames(catalog, saveMods, defOwners);
                    if (scanned.Count > 0)
                        knownDefs = scanned;
                }
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Skipped local mod/def cross-check: {ex.Message}");
            }
        }

        return (installedMods, knownDefs, defOwners);
    }

    private static HashSet<string> ScanCatalogDefNames(
        ModCatalog catalog,
        IReadOnlyList<SaveModEntry> saveMods,
        Dictionary<string, string> defOwners)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeIds = new HashSet<string>(
            saveMods.Select(m => ModRules.NormalizeId(m.PackageId)),
            StringComparer.OrdinalIgnoreCase);

        var relevantMods = new List<InstalledMod>();
        var seenRoots = new HashSet<string>(StringComparer.Ordinal);

        foreach (var mod in catalog.Mods)
        {
            if (mod.IsOfficial || activeIds.Contains(mod.PackageId))
            {
                if (seenRoots.Add(mod.Root))
                    relevantMods.Add(mod);
            }
        }

        var activeForScan = new HashSet<string>(relevantMods.Select(m => m.PackageId), StringComparer.OrdinalIgnoreCase);
        foreach (var mod in relevantMods)
        {
            var scanned = DefContentScanner.Scan(mod.Root, activeForScan);
            foreach (var defFile in scanned.DefFiles)
                ScanDefNamesStreaming(defFile.FullPath, mod.PackageId, known, defOwners);
        }

        return known;
    }

    private static void ScanDefNamesStreaming(
        string filePath,
        string modPackageId,
        HashSet<string> knownDefs,
        Dictionary<string, string> defOwners)
    {
        try
        {
            using var stream = OpenReadStream(filePath);
            using var reader = CreateSecureReader(stream);

            var depth = 0;
            var inDefs = false;
            var readingDefName = false;
            var sb = new StringBuilder(64);
            var tooLong = false;

            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (depth == 0)
                        {
                            inDefs = string.Equals(reader.LocalName, "Defs", StringComparison.Ordinal);
                            if (!inDefs)
                                return;
                        }
                        else if (inDefs && depth == 2 && string.Equals(reader.LocalName, "defName", StringComparison.Ordinal))
                        {
                            readingDefName = !reader.IsEmptyElement;
                            sb.Clear();
                            tooLong = false;
                        }

                        if (!reader.IsEmptyElement)
                            depth++;
                        break;

                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        if (readingDefName)
                            AppendBounded(sb, reader.Value, ref tooLong);
                        break;

                    case XmlNodeType.EndElement:
                        if (readingDefName && depth == 3 && !tooLong)
                        {
                            var name = sb.ToString().Trim();
                            if (name.Length > 0)
                            {
                                knownDefs.Add(name);
                                defOwners.TryAdd(name, modPackageId);
                            }

                            readingDefName = false;
                        }

                        depth = Math.Max(0, depth - 1);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // Ignore malformed mod XML during best-effort def catalog cross-check.
        }
    }

    private static SaveInspectionReport BuildBoundedReport(
        bool ok,
        string savePath,
        long fileSizeBytes,
        string? gameVersion,
        int totalModCount,
        IReadOnlyList<SaveModEntry> mods,
        IReadOnlyList<string> missingLocalMods,
        IReadOnlyList<MissingDefEntry> missingDefs,
        IReadOnlyList<BrokenScribeRefEntry> brokenScribeRefs,
        IReadOnlyList<OrphanedNodeEntry> orphanedNodes,
        int modFilteredCount,
        IReadOnlyList<string> warnings,
        string? modFilter,
        int limit,
        int? maxJsonBytes)
    {
        var modsList = mods.Take(limit).ToList();
        var missingModsList = missingLocalMods.Take(limit).ToList();
        var missingDefsList = missingDefs.Take(limit).ToList();
        var brokenRefsList = brokenScribeRefs.Take(limit).ToList();
        var orphansList = orphanedNodes.Take(limit).ToList();
        var warningsList = warnings.Take(limit).ToList();

        var modsLeftOut = mods.Count - modsList.Count;
        var missingModsLeftOut = missingLocalMods.Count - missingModsList.Count;
        var missingDefsLeftOut = missingDefs.Count - missingDefsList.Count;
        var brokenRefsLeftOut = brokenScribeRefs.Count - brokenRefsList.Count;
        var orphansLeftOut = orphanedNodes.Count - orphansList.Count;
        var warningsLeftOut = warnings.Count - warningsList.Count;

        SaveInspectionReport Build()
        {
            var leftOut = new SaveLeftOutCounts(
                modsLeftOut,
                missingModsLeftOut,
                missingDefsLeftOut,
                brokenRefsLeftOut,
                orphansLeftOut,
                warningsLeftOut);

            return new SaveInspectionReport(
                Ok: ok,
                SavePath: savePath,
                FileSizeBytes: fileSizeBytes,
                GameVersion: gameVersion,
                TotalModCount: totalModCount,
                Mods: modsList,
                MissingLocalMods: missingModsList,
                MissingDefs: missingDefsList,
                BrokenScribeRefs: brokenRefsList,
                OrphanedNodes: orphansList,
                ModFilteredCount: modFilteredCount,
                Warnings: warningsList,
                Truncated: leftOut.Total > 0,
                LeftOut: leftOut,
                ModFilter: modFilter);
        }

        var report = Build();
        if (maxJsonBytes is not { } budget || budget <= 0)
            return report;

        while (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(report, BudgetJsonOptions)) > budget)
        {
            // Trim mods and warnings first once they exceed a small preview so issues retain space.
            if (modsList.Count > 5)
            {
                var remove = Math.Max(1, modsList.Count / 2);
                modsList.RemoveRange(modsList.Count - remove, remove);
                modsLeftOut += remove;
            }
            else if (warningsList.Count > 2)
            {
                warningsList.RemoveAt(warningsList.Count - 1);
                warningsLeftOut++;
            }
            else if (!TrimLargestList(
                modsList, ref modsLeftOut,
                missingModsList, ref missingModsLeftOut,
                missingDefsList, ref missingDefsLeftOut,
                brokenRefsList, ref brokenRefsLeftOut,
                orphansList, ref orphansLeftOut,
                warningsList, ref warningsLeftOut))
            {
                break;
            }

            report = Build();
        }

        return report;
    }

    private static bool TrimLargestList(
        List<SaveModEntry> modsList, ref int modsLeftOut,
        List<string> missingModsList, ref int missingModsLeftOut,
        List<MissingDefEntry> missingDefsList, ref int missingDefsLeftOut,
        List<BrokenScribeRefEntry> brokenRefsList, ref int brokenRefsLeftOut,
        List<OrphanedNodeEntry> orphansList, ref int orphansLeftOut,
        List<string> warningsList, ref int warningsLeftOut)
    {
        var maxCount = Math.Max(
            Math.Max(Math.Max(modsList.Count, missingModsList.Count), Math.Max(missingDefsList.Count, brokenRefsList.Count)),
            Math.Max(orphansList.Count, warningsList.Count));

        if (maxCount == 0)
            return false;

        if (modsList.Count == maxCount)
        {
            modsList.RemoveAt(modsList.Count - 1);
            modsLeftOut++;
            return true;
        }

        if (missingDefsList.Count == maxCount)
        {
            missingDefsList.RemoveAt(missingDefsList.Count - 1);
            missingDefsLeftOut++;
            return true;
        }

        if (brokenRefsList.Count == maxCount)
        {
            brokenRefsList.RemoveAt(brokenRefsList.Count - 1);
            brokenRefsLeftOut++;
            return true;
        }

        if (orphansList.Count == maxCount)
        {
            orphansList.RemoveAt(orphansList.Count - 1);
            orphansLeftOut++;
            return true;
        }

        if (missingModsList.Count == maxCount)
        {
            missingModsList.RemoveAt(missingModsList.Count - 1);
            missingModsLeftOut++;
            return true;
        }

        warningsList.RemoveAt(warningsList.Count - 1);
        warningsLeftOut++;
        return true;
    }

    private static string? ClassifyPolyContainer(List<StackFrame> stack)
    {
        if (stack.Count == 0)
            return null;

        var parent = stack[^1].Name;
        if (parent == "comps")
            return "comp";
        if (parent == "hediffs")
            return "hediff";
        if (parent == "components")
        {
            var grandparent = stack.Count >= 2 ? stack[^2].Name : null;
            return grandparent switch
            {
                "game" => "gameComponent",
                "world" => "worldComponent",
                _ => "mapComponent",
            };
        }

        return null;
    }

    private static bool IsInsideGame(List<StackFrame> stack) =>
        stack.Count >= 2 && stack[1].Name == "game";

    private static string BuildCompactPath(List<StackFrame> stack, string childName)
    {
        var start = Math.Max(2, stack.Count - 3);
        var sb = new StringBuilder(48);
        for (var i = start; i < stack.Count; i++)
        {
            if (sb.Length > 0)
                sb.Append('/');
            sb.Append(stack[i].Name);
        }

        if (sb.Length > 0)
            sb.Append('/');
        sb.Append(childName);
        return sb.ToString();
    }

    private static string BuildCompactPath(List<StackFrame> stack, bool includeTop)
    {
        var end = includeTop ? stack.Count : stack.Count - 1;
        var start = Math.Max(2, end - 4);
        var sb = new StringBuilder(48);
        for (var i = start; i < end; i++)
        {
            if (sb.Length > 0)
                sb.Append('/');
            sb.Append(stack[i].Name);
        }

        return sb.ToString();
    }

    private static bool IsScribeReferenceToken(string text)
    {
        if (text.Length < 6 || text.Length > 128)
            return false;

        var hasPrefix = text.StartsWith("Thing_", StringComparison.Ordinal)
            || text.StartsWith("Pawn_", StringComparison.Ordinal)
            || text.StartsWith("Faction_", StringComparison.Ordinal);

        if (!hasPrefix)
            return false;

        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
                return false;
        }

        return true;
    }

    private static bool IsMalformedOrNullRef(string refId)
    {
        var sep = refId.IndexOf('_');
        if (sep < 0 || sep == refId.Length - 1)
            return true;

        var suffix = refId.AsSpan(sep + 1);
        return suffix.Equals("null", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("None", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("-1", StringComparison.Ordinal);
    }

    private static bool IsVanillaClassName(string className)
    {
        if (!className.Contains('.', StringComparison.Ordinal))
            return true;

        return className.StartsWith("Verse.", StringComparison.Ordinal)
            || className.StartsWith("RimWorld.", StringComparison.Ordinal)
            || className.StartsWith("LudeonTK.", StringComparison.Ordinal)
            || className.StartsWith("UnityEngine.", StringComparison.Ordinal)
            || className.StartsWith("System.", StringComparison.Ordinal);
    }

    private static HashSet<string> BuildModMatchTokens(string normalizedPackageId, string? modName)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddSignificantTokens(tokens, normalizedPackageId);
        if (!string.IsNullOrWhiteSpace(modName))
        {
            var compact = new string(modName.Where(char.IsLetterOrDigit).ToArray());
            if (compact.Length >= 3 && !GenericModTokens.Contains(compact))
                tokens.Add(compact);
            AddSignificantTokens(tokens, modName);
        }

        return tokens;
    }

    private static void AddSignificantTokens(HashSet<string> tokens, string raw)
    {
        foreach (var part in raw.Split(['.', '_', '-', ' ', ':', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length >= 3 && !GenericModTokens.Contains(part))
                tokens.Add(part);
        }
    }

    private static string? MatchMissingMod(
        string className,
        List<(SaveModEntry Mod, HashSet<string> Tokens)> missingModTokens)
    {
        if (missingModTokens.Count == 0)
            return null;

        var classNamespace = className.Contains('.', StringComparison.Ordinal)
            ? className[..className.LastIndexOf('.')]
            : className;

        foreach (var (mod, tokens) in missingModTokens)
        {
            foreach (var token in tokens)
            {
                if (classNamespace.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || className.StartsWith(token + "_", StringComparison.OrdinalIgnoreCase))
                {
                    return mod.PackageId;
                }
            }
        }

        return null;
    }

    private static bool MatchesModFilter(
        string normalizedFilter,
        HashSet<string> filterTokens,
        string? attributedMod,
        string identifier,
        string? contextPath)
    {
        if (attributedMod is not null
            && ModRules.NormalizeId(attributedMod).Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (identifier.Contains(normalizedFilter, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var token in filterTokens)
        {
            if (identifier.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
            if (contextPath is not null && contextPath.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static IReadOnlyList<SaveModEntry> BuildModEntries(
        List<string> modIds,
        List<string> modNames,
        List<string> modSteamIds)
    {
        var count = modIds.Count;
        var list = new List<SaveModEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var id = modIds[i].Trim();
            var name = i < modNames.Count && !string.IsNullOrWhiteSpace(modNames[i])
                ? modNames[i].Trim()
                : id;
            var steamId = i < modSteamIds.Count
                && !string.IsNullOrWhiteSpace(modSteamIds[i])
                && modSteamIds[i].Trim() != "0"
                ? modSteamIds[i].Trim()
                : null;
            list.Add(new SaveModEntry(id, name, i, steamId));
        }

        return list;
    }

    private static void IncrementCount(Dictionary<string, CountedOccurrence> map, string key, string path)
    {
        if (map.TryGetValue(key, out var existing))
            existing.Count++;
        else
            map[key] = new CountedOccurrence(path);
    }

    private static void AppendBounded(StringBuilder sb, string value, ref bool tooLong)
    {
        if (tooLong || string.IsNullOrEmpty(value))
            return;

        if (sb.Length + value.Length > MaxLeafTextChars)
        {
            tooLong = true;
            sb.Clear();
            return;
        }

        sb.Append(value);
    }

    private static string ValidateSavePath(string savePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savePath);
        var fullPath = Path.GetFullPath(savePath);
        if (!File.Exists(fullPath))
            throw new SubcoreException($"Save file not found: {fullPath}");
        return fullPath;
    }

    private static FileStream OpenReadStream(string fullPath) =>
        new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 65536, FileOptions.SequentialScan);

    private static XmlReader CreateSecureReader(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            MaxCharactersFromEntities = 0,
            CheckCharacters = true,
        };
        return XmlReader.Create(stream, settings);
    }

    private static SubcoreException MapXmlException(string fullPath, XmlException ex)
    {
        if (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase))
            return new SubcoreException($"Save file '{fullPath}' was rejected: DTD/XXE declarations are prohibited.");

        return new SubcoreException($"Save file '{fullPath}' contains malformed XML: {ex.Message}");
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B",
    };
}
