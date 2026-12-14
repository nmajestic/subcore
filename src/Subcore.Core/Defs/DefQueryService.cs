using System.Xml.Linq;
using Subcore.Core.Configuration;
using Subcore.Core.Index;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;

namespace Subcore.Core.Defs;

public sealed record DefFindResult(
    bool Ok,
    string BuildKey,
    string? Query,
    string? DefType,
    string? ModFilter,
    IReadOnlyList<string> Results,
    int Total,
    int LeftOut,
    string? Breakdown,
    string? Hint,
    string? Error = null);

public sealed record DefShowResult(
    bool Ok,
    string BuildKey,
    string Target,
    string Mode,
    string? DefType,
    string? DefName,
    string? XmlName,
    string? ParentName,
    bool IsAbstract,
    string? ModPackageId,
    string? SourceFile,
    int StartLine,
    IReadOnlyList<string>? InheritanceChain,
    string? Xml,
    IReadOnlyList<string>? Provenance,
    IReadOnlyList<string>? Warnings,
    string? Hint,
    string? Error = null);

public sealed record DefFieldsResult(
    bool Ok,
    string BuildKey,
    string XmlTypeName,
    string? ResolvedType,
    string? BaseType,
    bool HasCustomXmlLoader,
    IReadOnlyList<string> Results,
    int Total,
    int LeftOut,
    string? Hint,
    string? Error = null);

public sealed record DefRefsResult(
    bool Ok,
    string BuildKey,
    string Target,
    IReadOnlyList<string> Results,
    int IncomingCount,
    int OutgoingCount,
    int Total,
    int LeftOut,
    string? Hint,
    string? Error = null);

/// <summary>
/// Shared query and orchestration layer for RimWorld XML defs and patches, consumed by both
/// <c>Subcore.Cli</c> and <c>Subcore.Mcp</c>.
/// </summary>
public static class DefQueryService
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;

    private sealed record FindCandidate(
        int Rank,
        string DefType,
        string DisplayName,
        string ModPackageId,
        string Line);

    public static (string? PackageId, string? ModName, string? ModRoot) ResolveTargetMod(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        string? modArg)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(overrides);

        if (string.IsNullOrWhiteSpace(modArg))
        {
            var cwdRepo = TryFindModRepo(Environment.CurrentDirectory);
            return cwdRepo is null
                ? (null, null, null)
                : (cwdRepo.PackageId, cwdRepo.Name, cwdRepo.Root);
        }

        var trimmed = modArg.Trim();

        if (Directory.Exists(trimmed))
        {
            var repo = TryFindModRepo(Path.GetFullPath(trimmed));
            if (repo is not null)
                return (repo.PackageId, repo.Name, repo.Root);
        }

        var resolver = new PathResolver(host, config, overrides);

        try
        {
            var projectsDir = resolver.ProjectsDir().Path;
            if (Directory.Exists(projectsDir))
            {
                var projects = ProjectMods.Find(projectsDir, config.IgnoreProjects);
                var matchedProject = projects.Mods
                    .Select(m => m.Mod)
                    .FirstOrDefault(m => m is not null && (
                        string.Equals(m.PackageId, trimmed, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m.Name, trimmed, StringComparison.OrdinalIgnoreCase)));
                if (matchedProject is not null)
                    return (matchedProject.PackageId, matchedProject.Name, matchedProject.Root);
            }
        }
        catch (SubcoreException)
        {
            // Projects dir may be unconfigured when querying installed mods directly.
        }

        try
        {
            var gameDir = resolver.GameDir().Path;
            if (Directory.Exists(gameDir))
            {
                var catalog = ModCatalog.Load(gameDir);
                var matchedInstalled = catalog.Mods.FirstOrDefault(m =>
                    string.Equals(m.PackageId, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                if (matchedInstalled is not null)
                    return (matchedInstalled.PackageId, matchedInstalled.Name, matchedInstalled.Root);
            }
        }
        catch (SubcoreException)
        {
            // Ignore when game dir is unavailable; caller will receive the not-found error below.
        }

        throw new SubcoreException($"Mod '{trimmed}' was not found as a mod folder, project, or installed mod.");
    }

    public static DefFindResult FindDefs(
        DefDatabaseHandle handle,
        string? query,
        string? defType,
        string? modFilter,
        int limit = DefaultLimit,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var clampedLimit = ClampLimit(limit);
        var q = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var typeFilter = string.IsNullOrWhiteSpace(defType) ? null : defType.Trim();
        var mod = string.IsNullOrWhiteSpace(modFilter) ? null : modFilter.Trim();

        var candidates = new List<FindCandidate>();
        foreach (var dbPath in EnumerateDbPaths(handle, includeMods))
            ReadFindCandidates(dbPath, q, typeFilter, mod, candidates);

        candidates.Sort((a, b) =>
        {
            var cmp = a.Rank.CompareTo(b.Rank);
            if (cmp != 0)
                return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (cmp != 0)
                return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.DefType, b.DefType);
        });

        var total = candidates.Count;
        var results = candidates.Take(clampedLimit).Select(c => c.Line).ToList();
        var leftOut = Math.Max(0, total - results.Count);

        string? breakdown = null;
        string? hint = null;
        if (leftOut > 0)
        {
            var topTypes = candidates
                .GroupBy(c => c.DefType, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Take(4)
                .Select(g => $"{g.Key} ({g.Count()})");
            var topMods = candidates
                .GroupBy(c => c.ModPackageId, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Take(3)
                .Select(g => $"{g.Key} ({g.Count()})");
            breakdown = $"types: {string.Join(", ", topTypes)}; mods: {string.Join(", ", topMods)}";
            hint = $"Showing {results.Count} of {total}. Narrow with def_type, mod, or a more specific query, or raise limit (max {MaxLimit}).";
        }
        else if (total == 0)
        {
            hint = "No matching defs found. Try a broader query or include_mods=true.";
        }

        return new DefFindResult(
            Ok: true,
            BuildKey: handle.BuildKey,
            Query: q,
            DefType: typeFilter,
            ModFilter: mod,
            Results: results,
            Total: total,
            LeftOut: leftOut,
            Breakdown: breakdown,
            Hint: hint);
    }

    public static DefShowResult ShowDef(
        DefDatabaseHandle handle,
        string target,
        string? defType,
        DefResolutionMode mode,
        bool includeProvenance,
        IPatchApplicator? patchApplicator,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (string.IsNullOrWhiteSpace(target))
        {
            return new DefShowResult(
                Ok: false,
                BuildKey: handle.BuildKey,
                Target: string.Empty,
                Mode: FormatMode(mode),
                DefType: defType,
                DefName: null,
                XmlName: null,
                ParentName: null,
                IsAbstract: false,
                ModPackageId: null,
                SourceFile: null,
                StartLine: 0,
                InheritanceChain: null,
                Xml: null,
                Provenance: null,
                Warnings: null,
                Hint: "Provide a defName or Name attribute to inspect.",
                Error: "target is required.");
        }

        var trimmedTarget = target.Trim();
        var trimmedType = string.IsNullOrWhiteSpace(defType) ? null : defType.Trim();
        var resolved = DefInheritanceResolver.ResolveSingleFromDatabase(
            handle,
            trimmedTarget,
            trimmedType,
            mode,
            patchApplicator,
            includeMods);

        if (resolved is null)
        {
            return new DefShowResult(
                Ok: false,
                BuildKey: handle.BuildKey,
                Target: trimmedTarget,
                Mode: FormatMode(mode),
                DefType: trimmedType,
                DefName: null,
                XmlName: null,
                ParentName: null,
                IsAbstract: false,
                ModPackageId: null,
                SourceFile: null,
                StartLine: 0,
                InheritanceChain: null,
                Xml: null,
                Provenance: null,
                Warnings: null,
                Hint: "Use `find` to search available defs.",
                Error: $"Def '{trimmedTarget}' not found{(trimmedType is not null ? $" for type '{trimmedType}'" : "")}.");
        }

        var provenanceLines = includeProvenance
            ? resolved.Provenance.Select(p => $"{p.FieldPath} <- {p.SourceLabel}").ToList()
            : null;

        return new DefShowResult(
            Ok: true,
            BuildKey: handle.BuildKey,
            Target: trimmedTarget,
            Mode: FormatMode(mode),
            DefType: resolved.DefType,
            DefName: resolved.DefName,
            XmlName: resolved.XmlName,
            ParentName: resolved.ParentName,
            IsAbstract: resolved.IsAbstract,
            ModPackageId: resolved.ModPackageId,
            SourceFile: resolved.SourceFile,
            StartLine: resolved.StartLine,
            InheritanceChain: resolved.InheritanceChain,
            Xml: resolved.FinalXml.ToString(SaveOptions.None),
            Provenance: provenanceLines,
            Warnings: resolved.Warnings.Count > 0 ? resolved.Warnings : null,
            Hint: null);
    }

    public static DefFieldsResult ListFields(
        SourceIndexHandle sourceHandle,
        string xmlTypeName,
        string? filter = null,
        int limit = DefaultLimit,
        bool includeMods = false)
    {
        ArgumentNullException.ThrowIfNull(sourceHandle);

        if (string.IsNullOrWhiteSpace(xmlTypeName))
        {
            return new DefFieldsResult(
                Ok: false,
                BuildKey: sourceHandle.BuildKey,
                XmlTypeName: string.Empty,
                ResolvedType: null,
                BaseType: null,
                HasCustomXmlLoader: false,
                Results: [],
                Total: 0,
                LeftOut: 0,
                Hint: "Provide a Def or XML class name such as ThingDef.",
                Error: "target (XML type name) is required.");
        }

        var trimmedType = xmlTypeName.Trim();
        var clampedLimit = ClampLimit(limit);
        var trimmedFilter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();

        using var mapper = new DefFieldMapper(sourceHandle, includeMods);
        var schema = mapper.ResolveType(trimmedType);
        if (schema is null)
        {
            return new DefFieldsResult(
                Ok: false,
                BuildKey: sourceHandle.BuildKey,
                XmlTypeName: trimmedType,
                ResolvedType: null,
                BaseType: null,
                HasCustomXmlLoader: false,
                Results: [],
                Total: 0,
                LeftOut: 0,
                Hint: "Check the type name with `subcore src find`.",
                Error: $"Type '{trimmedType}' was not found in the symbol graph.");
        }

        IEnumerable<DefFieldInfo> fields = schema.Fields;
        if (trimmedFilter is not null)
        {
            fields = fields.Where(f =>
                f.Name.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase) ||
                f.LoadAliases.Any(a => a.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase)));
        }

        var matched = fields.ToList();
        var total = matched.Count;
        var results = matched.Take(clampedLimit).Select(FormatFieldLine).ToList();
        var leftOut = Math.Max(0, total - results.Count);

        var hint = leftOut > 0
            ? $"Showing {results.Count} of {total} fields. Filter by name or raise limit (max {MaxLimit})."
            : null;

        return new DefFieldsResult(
            Ok: true,
            BuildKey: sourceHandle.BuildKey,
            XmlTypeName: trimmedType,
            ResolvedType: schema.FullName,
            BaseType: schema.BaseTypeId is null ? null : SymbolId.StripPrefix(schema.BaseTypeId),
            HasCustomXmlLoader: schema.HasCustomXmlLoader,
            Results: results,
            Total: total,
            LeftOut: leftOut,
            Hint: hint);
    }

    public static DefRefsResult FindRefs(
        DefDatabaseHandle handle,
        string targetDefName,
        string? defType,
        int limit = DefaultLimit,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (string.IsNullOrWhiteSpace(targetDefName))
        {
            return new DefRefsResult(
                Ok: false,
                BuildKey: handle.BuildKey,
                Target: string.Empty,
                Results: [],
                IncomingCount: 0,
                OutgoingCount: 0,
                Total: 0,
                LeftOut: 0,
                Hint: "Provide a defName or parent Name.",
                Error: "target is required.");
        }

        var target = targetDefName.Trim();
        var typeFilter = string.IsNullOrWhiteSpace(defType) ? null : defType.Trim();
        var clampedLimit = ClampLimit(limit);

        var incoming = new List<string>();
        var outgoing = new List<string>();

        foreach (var dbPath in EnumerateDbPaths(handle, includeMods))
            ReadDefRefs(dbPath, target, typeFilter, incoming, outgoing);

        var combined = new List<string>(incoming.Count + outgoing.Count);
        combined.AddRange(incoming);
        combined.AddRange(outgoing);

        var total = combined.Count;
        var results = combined.Take(clampedLimit).ToList();
        var leftOut = Math.Max(0, total - results.Count);
        var hint = leftOut > 0
            ? $"Showing {results.Count} of {total} references ({incoming.Count} incoming, {outgoing.Count} outgoing). Raise limit (max {MaxLimit})."
            : total == 0
                ? "No incoming or outgoing references found."
                : null;

        return new DefRefsResult(
            Ok: true,
            BuildKey: handle.BuildKey,
            Target: target,
            Results: results,
            IncomingCount: incoming.Count,
            OutgoingCount: outgoing.Count,
            Total: total,
            LeftOut: leftOut,
            Hint: hint);
    }

    public static DefValidationReport CheckDefs(
        DefDatabaseHandle defHandle,
        SourceIndexHandle sourceHandle,
        string? targetModPackageId,
        string? targetModRoot,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(defHandle);
        ArgumentNullException.ThrowIfNull(sourceHandle);

        return DefValidator.ValidateFromDatabase(
            defHandle,
            sourceHandle,
            targetModPackageId,
            targetModRoot,
            includeMods);
    }

    public static PatchDryRunReport TestPatches(
        DefDatabaseHandle defHandle,
        PatchEngine engine,
        string? targetModPackageId,
        string? targetModName,
        string? targetModRoot,
        string? singlePatchFilePath,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(defHandle);
        ArgumentNullException.ThrowIfNull(engine);

        var relevantSources = includeMods
            ? defHandle.ActiveSources
            : defHandle.ActiveSources.Where(s => s.SourceKind is "core" or "dlc").ToList();

        var activePackageIds = new HashSet<string>(
            relevantSources.Select(s => s.ModPackageId),
            StringComparer.OrdinalIgnoreCase);

        var activeModNames = new HashSet<string>(
            relevantSources.Select(s => s.ModName),
            StringComparer.OrdinalIgnoreCase);

        var loadOrderByPkg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < relevantSources.Count; i++)
            loadOrderByPkg[relevantSources[i].ModPackageId] = i;

        var rawDefs = new List<RawDefRow>();
        var patchFiles = new List<DefPatchFileRow>();

        if (File.Exists(defHandle.GameDefsDbPath))
            ReadRawDefsAndPatches(defHandle.GameDefsDbPath, activePackageIds, rawDefs, patchFiles);

        if (includeMods && !string.IsNullOrWhiteSpace(defHandle.ModsDefsDbPath) && File.Exists(defHandle.ModsDefsDbPath))
            ReadRawDefsAndPatches(defHandle.ModsDefsDbPath, activePackageIds, rawDefs, patchFiles);

        var effectiveTargetPkg = string.IsNullOrWhiteSpace(targetModPackageId) ? "local.patch" : targetModPackageId.Trim();
        var effectiveTargetName = string.IsNullOrWhiteSpace(targetModName) ? effectiveTargetPkg : targetModName.Trim();

        activePackageIds.Add(effectiveTargetPkg);
        activeModNames.Add(effectiveTargetName);

        LoadedModDefs? loadedTarget = null;
        if (!string.IsNullOrWhiteSpace(targetModRoot) && Directory.Exists(targetModRoot))
        {
            loadedTarget = DefLoader.LoadMod(
                effectiveTargetPkg,
                effectiveTargetName,
                "project",
                targetModRoot,
                relevantSources.Count,
                activePackageIds);

            if (!loadOrderByPkg.ContainsKey(effectiveTargetPkg))
            {
                loadOrderByPkg[effectiveTargetPkg] = relevantSources.Count;
                rawDefs.AddRange(loadedTarget.Defs);
            }
        }

        rawDefs.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, a.StartLine, b.ModPackageId, b.SourceFile, b.StartLine, loadOrderByPkg));
        patchFiles.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, 0, b.ModPackageId, b.SourceFile, 0, loadOrderByPkg));

        var rawDoc = DefInheritanceResolver.BuildRawDefsDocument(rawDefs, activePackageIds, out _);

        if (!string.IsNullOrWhiteSpace(singlePatchFilePath))
        {
            var fullPatchPath = Path.GetFullPath(singlePatchFilePath);
            if (!File.Exists(fullPatchPath))
                throw new SubcoreException($"Patch file not found: {fullPatchPath}");

            var officialIds = new HashSet<string>(
                relevantSources.Where(s => s.SourceKind is "core" or "dlc").Select(s => s.ModPackageId),
                StringComparer.OrdinalIgnoreCase);

            List<DefPatchFileRow> earlierPatches;
            if (!string.IsNullOrWhiteSpace(targetModPackageId) && loadOrderByPkg.TryGetValue(targetModPackageId, out var targetOrder))
            {
                earlierPatches = patchFiles
                    .Where(p => loadOrderByPkg.TryGetValue(p.ModPackageId, out var ord) && ord < targetOrder)
                    .ToList();
            }
            else
            {
                earlierPatches = patchFiles
                    .Where(p => officialIds.Contains(p.ModPackageId))
                    .ToList();
            }

            return engine.DryRunSingleFile(
                rawDoc,
                earlierPatches,
                fullPatchPath,
                effectiveTargetPkg,
                effectiveTargetName,
                activePackageIds,
                activeModNames);
        }

        if (string.IsNullOrWhiteSpace(targetModPackageId) && string.IsNullOrWhiteSpace(targetModRoot))
            throw new SubcoreException("Specify a mod path, packageId, or --file <patch.xml> to test patches.");

        IReadOnlyList<DefPatchFileRow> targetPatches = loadedTarget is not null
            ? loadedTarget.Patches
            : patchFiles
                .Where(p => string.Equals(p.ModPackageId, effectiveTargetPkg, StringComparison.OrdinalIgnoreCase))
                .ToList();

        List<DefPatchFileRow> modEarlierPatches;
        if (loadOrderByPkg.TryGetValue(effectiveTargetPkg, out var modOrder))
        {
            modEarlierPatches = patchFiles
                .Where(p => loadOrderByPkg.TryGetValue(p.ModPackageId, out var ord) && ord < modOrder)
                .ToList();
        }
        else
        {
            modEarlierPatches = patchFiles;
        }

        return engine.DryRun(
            rawDoc,
            modEarlierPatches,
            targetPatches,
            effectiveTargetPkg,
            activePackageIds,
            activeModNames);
    }

    private static ModRepo? TryFindModRepo(string folder)
    {
        try
        {
            for (DirectoryInfo? dir = new(folder); dir is not null; dir = dir.Parent)
            {
                if (ModRepo.IsRepo(dir.FullName))
                    return ModRepo.Open(dir.FullName);
            }
        }
        catch (SubcoreException)
        {
            return null;
        }

        return null;
    }

    private static int ClampLimit(int limit) => Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);

    private static string FormatMode(DefResolutionMode mode) => mode switch
    {
        DefResolutionMode.Raw => "raw",
        DefResolutionMode.AsWritten => "written",
        _ => "loaded",
    };

    private static IEnumerable<string> EnumerateDbPaths(DefDatabaseHandle handle, bool includeMods)
    {
        if (File.Exists(handle.GameDefsDbPath))
            yield return handle.GameDefsDbPath;
        if (includeMods && !string.IsNullOrWhiteSpace(handle.ModsDefsDbPath) && File.Exists(handle.ModsDefsDbPath))
            yield return handle.ModsDefsDbPath;
    }

    private static void ReadFindCandidates(
        string dbPath,
        string? query,
        string? defType,
        string? modFilter,
        List<FindCandidate> candidates)
    {
        using var conn = DefDatabaseSchema.Open(dbPath, readOnly: true);
        using var cmd = conn.CreateCommand();

        var clauses = new List<string>();
        if (defType is not null)
        {
            clauses.Add("def_type = $defType COLLATE NOCASE");
            cmd.Parameters.AddWithValue("$defType", defType);
        }

        if (modFilter is not null)
        {
            clauses.Add("(mod_package_id = $mod COLLATE NOCASE OR mod_name = $mod COLLATE NOCASE)");
            cmd.Parameters.AddWithValue("$mod", modFilter);
        }

        if (query is not null)
        {
            clauses.Add("(def_name LIKE $like ESCAPE '\\' OR xml_name LIKE $like ESCAPE '\\' OR label LIKE $like ESCAPE '\\' OR def_type LIKE $like ESCAPE '\\')");
            cmd.Parameters.AddWithValue("$like", $"%{EscapeLike(query)}%");
        }

        var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;
        cmd.CommandText = $"""
            SELECT def_type, def_name, xml_name, is_abstract, label, mod_package_id, source_file, start_line
            FROM defs
            {where};
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var rowType = reader.GetString(0);
            var defName = reader.IsDBNull(1) ? null : reader.GetString(1);
            var xmlName = reader.IsDBNull(2) ? null : reader.GetString(2);
            var isAbstract = reader.GetInt32(3) != 0;
            var label = reader.IsDBNull(4) ? null : reader.GetString(4);
            var pkgId = reader.GetString(5);
            var sourceFile = reader.GetString(6);
            var startLine = reader.GetInt32(7);

            var displayName = defName ?? xmlName ?? "(unnamed)";
            var rank = ComputeFindRank(query, rowType, defName, xmlName);
            var labelPart = label is not null ? $"(\"{label}\") " : string.Empty;
            var abstractTag = isAbstract ? " [abstract]" : string.Empty;
            var line = $"{rowType} | {displayName} {labelPart}[{pkgId}]{abstractTag} — {sourceFile}:{startLine}";

            candidates.Add(new FindCandidate(rank, rowType, displayName, pkgId, line));
        }
    }

    private static int ComputeFindRank(string? query, string defType, string? defName, string? xmlName)
    {
        if (query is null)
            return 0;

        if (string.Equals(defName, query, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(xmlName, query, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if ((defName is not null && defName.StartsWith(query, StringComparison.OrdinalIgnoreCase)) ||
            (xmlName is not null && xmlName.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
        {
            return 1;
        }

        if ((defName is not null && defName.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
            (xmlName is not null && xmlName.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return 2;
        }

        return string.Equals(defType, query, StringComparison.OrdinalIgnoreCase) ? 3 : 4;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private static string FormatFieldLine(DefFieldInfo f)
    {
        var defaultPart = f.DefaultValue is not null ? $" = {f.DefaultValue}" : string.Empty;
        var aliasPart = f.LoadAliases.Count > 0 ? $" [alias: {string.Join(", ", f.LoadAliases)}]" : string.Empty;

        var attrs = new List<string>();
        if (f.IsUnsaved)
            attrs.Add("unsaved");
        if (f.IsNoTranslate)
            attrs.Add("noTranslate");
        if (f.IsMustTranslate)
            attrs.Add("mustTranslate");
        if (f.Kind == XmlFieldKind.CustomXml || f.ElementHasCustomXml)
            attrs.Add("customXml");
        if (f.EnumValues is { Count: > 0 })
        {
            var sample = string.Join(", ", f.EnumValues.Take(5));
            var suffix = f.EnumValues.Count > 5 ? ", ..." : string.Empty;
            attrs.Add($"enum: {sample}{suffix}");
        }

        var attrPart = attrs.Count > 0 ? " " + string.Join(" ", attrs.Select(a => $"[{a}]")) : string.Empty;
        return $"{f.Name} : {f.FieldTypeName}{defaultPart}{aliasPart}{attrPart}";
    }

    private static void ReadDefRefs(
        string dbPath,
        string target,
        string? defType,
        List<string> incoming,
        List<string> outgoing)
    {
        using var conn = DefDatabaseSchema.Open(dbPath, readOnly: true);

        var defDisplayByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var defsCmd = conn.CreateCommand())
        {
            defsCmd.CommandText = "SELECT key, def_type, def_name, xml_name, mod_package_id FROM defs;";
            using var reader = defsCmd.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var rowType = reader.GetString(1);
                var dName = reader.IsDBNull(2) ? null : reader.GetString(2);
                var xName = reader.IsDBNull(3) ? null : reader.GetString(3);
                var pkg = reader.GetString(4);
                defDisplayByKey[key] = $"{rowType} | {dName ?? xName ?? "(unnamed)"} [{pkg}]";
            }
        }

        using (var inCmd = conn.CreateCommand())
        {
            inCmd.CommandText = """
                SELECT source_id, source_mod, target_def_type, kind, field_path
                FROM def_refs
                WHERE target_def_name = $target COLLATE NOCASE;
                """;
            inCmd.Parameters.AddWithValue("$target", target);

            using var reader = inCmd.ExecuteReader();
            while (reader.Read())
            {
                var sourceId = reader.GetString(0);
                var sourceMod = reader.GetString(1);
                var targetType = reader.IsDBNull(2) ? null : reader.GetString(2);
                var kind = reader.GetString(3);
                var fieldPath = reader.IsDBNull(4) ? null : reader.GetString(4);

                if (defType is not null && targetType is not null &&
                    !string.Equals(targetType, defType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var sourceDisplay = string.Equals(kind, DefRefKinds.DefOf, StringComparison.Ordinal)
                    ? $"{SymbolId.StripPrefix(sourceId)} [{sourceMod}]"
                    : defDisplayByKey.TryGetValue(sourceId, out var d) ? d : sourceId;

                var pathPart = fieldPath is not null ? $" ({fieldPath})" : string.Empty;
                incoming.Add($"in:{kind} | {sourceDisplay}{pathPart}");
            }
        }

        var targetKeys = new List<string>();
        using (var keyCmd = conn.CreateCommand())
        {
            keyCmd.CommandText = defType is null
                ? "SELECT key FROM defs WHERE def_name = $target COLLATE NOCASE OR xml_name = $target COLLATE NOCASE;"
                : "SELECT key FROM defs WHERE (def_name = $target COLLATE NOCASE OR xml_name = $target COLLATE NOCASE) AND def_type = $defType COLLATE NOCASE;";
            keyCmd.Parameters.AddWithValue("$target", target);
            if (defType is not null)
                keyCmd.Parameters.AddWithValue("$defType", defType);

            using var reader = keyCmd.ExecuteReader();
            while (reader.Read())
                targetKeys.Add(reader.GetString(0));
        }

        foreach (var key in targetKeys)
        {
            using var outCmd = conn.CreateCommand();
            outCmd.CommandText = """
                SELECT target_def_name, kind, field_path
                FROM def_refs
                WHERE source_id = $sourceId;
                """;
            outCmd.Parameters.AddWithValue("$sourceId", key);

            using var reader = outCmd.ExecuteReader();
            while (reader.Read())
            {
                var targetName = reader.GetString(0);
                var kind = reader.GetString(1);
                var fieldPath = reader.IsDBNull(2) ? null : reader.GetString(2);
                var pathPart = fieldPath is not null ? $" ({fieldPath})" : string.Empty;
                outgoing.Add($"out:{kind} | {targetName}{pathPart}");
            }
        }
    }

    private static void ReadRawDefsAndPatches(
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
                var pkgId = reader.GetString(10);
                if (!activePackageIds.Contains(pkgId))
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
                    pkgId,
                    reader.GetString(11),
                    reader.GetString(12),
                    reader.GetString(13),
                    reader.GetInt32(14),
                    reader.GetInt32(15),
                    reader.GetString(16)));
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT key, mod_package_id, mod_name, source_file, full_file_path, raw_xml
                FROM def_patches;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var pkgId = reader.GetString(1);
                if (!activePackageIds.Contains(pkgId))
                    continue;

                patchFiles.Add(new DefPatchFileRow(
                    reader.GetString(0),
                    pkgId,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5)));
            }
        }
    }

    private static int CompareByLoadOrder(
        string pkgA,
        string fileA,
        int lineA,
        string pkgB,
        string fileB,
        int lineB,
        Dictionary<string, int> loadOrderByPkg)
    {
        var ordA = loadOrderByPkg.TryGetValue(pkgA, out var a) ? a : int.MaxValue;
        var ordB = loadOrderByPkg.TryGetValue(pkgB, out var b) ? b : int.MaxValue;
        var cmp = ordA.CompareTo(ordB);
        if (cmp != 0)
            return cmp;

        cmp = StringComparer.OrdinalIgnoreCase.Compare(fileA, fileB);
        if (cmp != 0)
            return cmp;

        return lineA.CompareTo(lineB);
    }
}
