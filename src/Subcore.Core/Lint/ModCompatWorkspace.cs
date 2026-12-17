using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;

namespace Subcore.Core.Lint;

internal sealed record ProfileFinding(
    LintSeverity Severity,
    string Area,
    string Code,
    string Message,
    string? File = null,
    int? Line = null,
    string? FixHint = null);

internal sealed record TargetModInfo(
    string PackageId,
    string ModName,
    HashSet<string> DeclaredDependencies);

internal sealed record LoadFolderResolution(
    IReadOnlyList<string> ExistingFullFolders,
    IReadOnlyList<string> ActiveRelativeFolders,
    IReadOnlyList<ProfileFinding> Issues);

internal sealed record ProfileDefScan(
    IReadOnlyList<RawDefRow> LoadedDefs,
    IReadOnlyList<DefPatchFileRow> LoadedPatches,
    int ActiveDefCount,
    int GatedDefCount,
    IReadOnlyList<ProfileFinding> XmlIssues);

internal static class ModCompatWorkspace
{
    internal static readonly HashSet<string> SkippedHarmonyFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "0Harmony.dll",
        "Lib.Harmony.dll",
        "Subcore.Link.dll",
    };

    internal static TargetModInfo ReadTargetModInfo(string modRoot)
    {
        var fallbackId = Path.GetFileName(modRoot).ToLowerInvariant();
        var aboutDir = Path.Combine(modRoot, "About");
        var aboutFile = Directory.Exists(aboutDir)
            ? Directory.GetFiles(aboutDir).FirstOrDefault(f => Path.GetFileName(f).Equals("About.xml", StringComparison.OrdinalIgnoreCase))
            : null;

        if (aboutFile is null)
            return new TargetModInfo(fallbackId, fallbackId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        try
        {
            var doc = XDocument.Load(aboutFile);
            var root = doc.Root;
            if (root is null)
                return new TargetModInfo(fallbackId, fallbackId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            var pkgId = TextHelpers.TrimOrNull(root.Element("packageId")?.Value)?.ToLowerInvariant() ?? fallbackId;
            var name = TextHelpers.TrimOrNull(root.Element("name")?.Value) ?? pkgId;
            var rules = ModRules.Read(root);
            var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dep in rules.Dependencies)
            {
                deps.Add(dep.PackageId);
                foreach (var alt in dep.Alternatives)
                    deps.Add(alt);
            }

            return new TargetModInfo(pkgId, name, deps);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return new TargetModInfo(fallbackId, fallbackId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }
    }

    internal static void LoadSharedUniverse(
        string targetModRoot,
        TargetModInfo targetInfo,
        HashSet<string> unionPackageIds,
        ModCompatOptions options,
        Dictionary<string, string> modNamesByPkg,
        List<RawDefRow> baseDefs,
        List<DefPatchFileRow> basePatches,
        List<(string ModPackageId, string AssemblyPath)> otherModAssemblies)
    {
        var loadedFromDb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (options.DefDatabase is not null)
        {
            foreach (var source in options.DefDatabase.ActiveSources)
            {
                if (!string.IsNullOrWhiteSpace(source.ModName))
                    modNamesByPkg[source.ModPackageId] = source.ModName;
            }

            var wantedFromDb = new HashSet<string>(
                unionPackageIds.Where(id => !string.Equals(id, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase);

            if (File.Exists(options.DefDatabase.GameDefsDbPath))
                ReadDefsAndPatchesFromDb(options.DefDatabase.GameDefsDbPath, wantedFromDb, baseDefs, basePatches, loadedFromDb);

            if (!string.IsNullOrWhiteSpace(options.DefDatabase.ModsDefsDbPath) && File.Exists(options.DefDatabase.ModsDefsDbPath))
                ReadDefsAndPatchesFromDb(options.DefDatabase.ModsDefsDbPath, wantedFromDb, baseDefs, basePatches, loadedFromDb);
        }

        ModCatalog? catalog = null;
        if (!string.IsNullOrWhiteSpace(options.GameDir) && Directory.Exists(Path.Combine(options.GameDir, "Data")))
        {
            try
            {
                catalog = ModCatalog.Load(options.GameDir);
                foreach (var mod in catalog.Mods)
                {
                    if (!string.IsNullOrWhiteSpace(mod.Name))
                        modNamesByPkg[mod.PackageId] = mod.Name;
                }
            }
            catch (SubcoreException)
            {
                catalog = null;
            }
        }

        if (catalog is not null)
        {
            var loadOrder = 0;
            foreach (var mod in catalog.Mods)
            {
                loadOrder++;
                if (string.Equals(mod.PackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!unionPackageIds.Contains(mod.PackageId))
                    continue;

                if (options.DefDatabase is null && !loadedFromDb.Contains(mod.PackageId))
                {
                    var kind = mod.Source switch
                    {
                        ModSource.Core => "core",
                        ModSource.Dlc => "dlc",
                        _ => "mod",
                    };
                    var loaded = DefLoader.LoadMod(mod.PackageId, mod.Name, kind, mod.Root, loadOrder, unionPackageIds);
                    baseDefs.AddRange(loaded.Defs);
                    basePatches.AddRange(loaded.Patches);
                    loadedFromDb.Add(mod.PackageId);
                }
            }
        }

        if (options.ExtraBaseDefs is not null)
        {
            foreach (var def in options.ExtraBaseDefs)
            {
                if (!string.Equals(def.ModPackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                {
                    baseDefs.Add(def);
                    if (!string.IsNullOrWhiteSpace(def.ModName) && !modNamesByPkg.ContainsKey(def.ModPackageId))
                        modNamesByPkg[def.ModPackageId] = def.ModName;
                }
            }
        }

        if (options.ExtraBasePatches is not null)
        {
            foreach (var patch in options.ExtraBasePatches)
            {
                if (!string.Equals(patch.ModPackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                {
                    basePatches.Add(patch);
                    if (!string.IsNullOrWhiteSpace(patch.ModName) && !modNamesByPkg.ContainsKey(patch.ModPackageId))
                        modNamesByPkg[patch.ModPackageId] = patch.ModName;
                }
            }
        }

        if (options.ModNamesByPackageId is not null)
        {
            foreach (var (pkg, name) in options.ModNamesByPackageId)
            {
                if (!string.IsNullOrWhiteSpace(pkg) && !string.IsNullOrWhiteSpace(name))
                    modNamesByPkg[pkg.Trim()] = name.Trim();
            }
        }

        if (options.OtherModAssemblies is not null)
        {
            otherModAssemblies.AddRange(options.OtherModAssemblies);
        }
        else if (options.SourceIndex is not null
            && !string.IsNullOrWhiteSpace(options.SourceIndex.ModsSymbolsDbPath)
            && File.Exists(options.SourceIndex.ModsSymbolsDbPath))
        {
            ReadOtherModAssembliesFromDb(options.SourceIndex.ModsSymbolsDbPath, unionPackageIds, targetInfo.PackageId, otherModAssemblies);
        }
        else if (catalog is not null)
        {
            var fullTargetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetModRoot));
            foreach (var mod in catalog.Mods)
            {
                if (mod.Source is not (ModSource.Local or ModSource.Workshop))
                    continue;
                if (!unionPackageIds.Contains(mod.PackageId))
                    continue;
                if (string.Equals(mod.PackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.Root)), fullTargetRoot, StringComparison.Ordinal))
                    continue;

                foreach (var dll in ModAssemblyIndexer.ResolveActiveAssemblyPaths(mod.Root, options.TargetVersion))
                {
                    if (!SkippedHarmonyFileNames.Contains(Path.GetFileName(dll)))
                        otherModAssemblies.Add((mod.PackageId, dll));
                }
            }
        }
    }

    private static void ReadDefsAndPatchesFromDb(
        string dbPath,
        HashSet<string> wantedPackageIds,
        List<RawDefRow> defs,
        List<DefPatchFileRow> patches,
        HashSet<string> loadedPackages)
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
                var pkg = reader.GetString(10);
                if (!wantedPackageIds.Contains(pkg))
                    continue;

                loadedPackages.Add(pkg);
                defs.Add(new RawDefRow(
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
                    pkg,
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
                var pkg = reader.GetString(1);
                if (!wantedPackageIds.Contains(pkg))
                    continue;

                loadedPackages.Add(pkg);
                patches.Add(new DefPatchFileRow(
                    reader.GetString(0),
                    pkg,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5)));
            }
        }
    }

    private static void ReadOtherModAssembliesFromDb(
        string modsSymbolsDbPath,
        HashSet<string> unionPackageIds,
        string targetPackageId,
        List<(string ModPackageId, string AssemblyPath)> output)
    {
        using var conn = SymbolGraphSchema.Open(modsSymbolsDbPath, readOnly: true);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, path, mod_package_id FROM assemblies WHERE path IS NOT NULL;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            var path = reader.GetString(1);
            var modPkg = reader.IsDBNull(2) ? name : reader.GetString(2);

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;
            if (string.Equals(modPkg, targetPackageId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!unionPackageIds.Contains(modPkg))
                continue;
            if (SkippedHarmonyFileNames.Contains(Path.GetFileName(path)))
                continue;

            output.Add((modPkg, Path.GetFullPath(path)));
        }
    }

    internal static LoadFolderResolution ResolveLoadFoldersForProfile(
        string modRoot,
        HashSet<string> activePackageIds,
        string targetVersion)
    {
        var issues = new List<ProfileFinding>();
        var existingFull = new List<string>();
        var activeRel = new List<string>();
        var seenFull = new HashSet<string>(StringComparer.Ordinal);
        var seenRel = new HashSet<string>(StringComparer.Ordinal);

        var loadFoldersFile = Directory.GetFiles(modRoot)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase));

        if (loadFoldersFile is null)
        {
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        var relFile = Path.GetRelativePath(modRoot, loadFoldersFile).Replace('\\', '/');
        XDocument doc;
        try
        {
            doc = XDocument.Load(loadFoldersFile, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            issues.Add(new ProfileFinding(
                LintSeverity.Error,
                "layout",
                "invalid_load_folders_xml",
                $"LoadFolders.xml is not valid XML: {ex.Message}",
                relFile,
                ex.LineNumber,
                "Fix the XML syntax error in LoadFolders.xml."));
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        var root = doc.Root;
        if (root is null)
        {
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        var versionPrefix = targetVersion + ".";
        var selectedSections = root.Elements()
            .Where(el =>
            {
                var name = el.Name.LocalName.TrimStart('v', 'V');
                return name.Equals(targetVersion, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        if (selectedSections.Count == 0)
        {
            selectedSections = root.Elements()
                .Where(el => el.Name.LocalName.Equals("default", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (selectedSections.Count == 0)
        {
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        foreach (var section in selectedSections)
        {
            foreach (var li in section.Elements("li"))
            {
                if (!LoadFolderConditionsMatch(li, activePackageIds))
                    continue;

                var rawValue = li.Value.Trim();
                if (!ModLinter.TryResolveLoadFolder(modRoot, rawValue, out var normalized, out var fullPath))
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "layout",
                        "load_folder_traversal",
                        $"LoadFolders.xml entry '{rawValue}' escapes the mod root.",
                        relFile,
                        LineOf(li),
                        "Use a relative path inside the mod folder."));
                    continue;
                }

                if (normalized.Length > 0 && !Directory.Exists(fullPath))
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "layout",
                        "missing_load_folder",
                        $"LoadFolders.xml references folder '{normalized}', which does not exist on disk.",
                        relFile,
                        LineOf(li),
                        $"Create '{normalized}' or remove/guard it in LoadFolders.xml."));
                    continue;
                }

                var displayRel = normalized.Length == 0 ? "/" : normalized;
                if (seenFull.Add(fullPath))
                    existingFull.Add(fullPath);
                if (seenRel.Add(displayRel))
                    activeRel.Add(displayRel);
            }
        }

        return new LoadFolderResolution(existingFull, activeRel, issues);
    }

    private static void AddFallbackFolders(
        string modRoot,
        string targetVersion,
        List<string> existingFull,
        List<string> activeRel,
        HashSet<string> seenFull,
        HashSet<string> seenRel)
    {
        (string Full, string Rel)[] candidates =
        [
            (modRoot, "/"),
            (Path.Combine(modRoot, "Common"), "Common"),
            (Path.Combine(modRoot, targetVersion), targetVersion),
        ];

        foreach (var (full, rel) in candidates)
        {
            if (!Directory.Exists(full))
                continue;

            var normalizedFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(full));
            if (seenFull.Add(normalizedFull))
                existingFull.Add(normalizedFull);
            if (seenRel.Add(rel))
                activeRel.Add(rel);
        }
    }

    private static bool LoadFolderConditionsMatch(XElement li, HashSet<string> activeIds)
    {
        var ifModActive = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModActive"));
        if (ifModActive.Count > 0 && !ifModActive.Any(activeIds.Contains))
            return false;

        var ifModActiveAll = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModActiveAll"));
        if (ifModActiveAll.Count > 0 && !ifModActiveAll.All(activeIds.Contains))
            return false;

        var ifModNotActive = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModNotActive"));
        if (ifModNotActive.Count > 0 && ifModNotActive.Any(activeIds.Contains))
            return false;

        var ifModNotActiveAll = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModNotActiveAll"));
        if (ifModNotActiveAll.Count > 0 && ifModNotActiveAll.All(activeIds.Contains))
            return false;

        return true;
    }

    internal static ProfileDefScan ScanProfileDefsAndPatches(
        string modRoot,
        IReadOnlyList<string> activeFullFolders,
        TargetModInfo targetInfo,
        HashSet<string> activePackageIds)
    {
        var defFiles = CollectXmlFiles(modRoot, activeFullFolders, "Defs");
        var patchFiles = CollectXmlFiles(modRoot, activeFullFolders, "Patches");

        var loadedDefs = new List<RawDefRow>();
        var loadedPatches = new List<DefPatchFileRow>();
        var xmlIssues = new List<ProfileFinding>();
        var activeDefCount = 0;
        var gatedDefCount = 0;

        foreach (var (rel, full) in defFiles)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Load(full, LoadOptions.SetLineInfo);
            }
            catch (XmlException ex)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "defs",
                    "invalid_def_xml",
                    $"Invalid XML in '{rel}': {ex.Message}",
                    rel,
                    ex.LineNumber,
                    $"Fix the XML syntax error in '{rel}'."));
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "defs",
                    "unreadable_def_xml",
                    $"Could not read '{rel}': {ex.Message}",
                    rel));
                continue;
            }

            if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Defs", StringComparison.Ordinal))
                continue;

            var idx = 0;
            foreach (var el in doc.Root.Elements())
            {
                var defType = el.Name.LocalName;
                var defName = TextHelpers.TrimOrNull(el.Element("defName")?.Value);
                var xmlName = TextHelpers.TrimOrNull(GetAttributeIgnoreCase(el, "Name"));
                var parentName = TextHelpers.TrimOrNull(GetAttributeIgnoreCase(el, "ParentName"));
                var isAbstract = string.Equals(GetAttributeIgnoreCase(el, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);
                var classAttr = TextHelpers.TrimOrNull(GetAttributeIgnoreCase(el, "Class"));
                var mayRequire = TextHelpers.TrimOrNull(GetAttributeIgnoreCase(el, "MayRequire"));
                var mayRequireAnyOf = TextHelpers.TrimOrNull(GetAttributeIgnoreCase(el, "MayRequireAnyOf"));
                var label = TextHelpers.TrimOrNull(el.Element("label")?.Value);
                var startLine = LineOf(el) ?? 1;
                var idSuffix = defName ?? xmlName ?? idx.ToString(CultureInfo.InvariantCulture);
                var key = $"{targetInfo.PackageId}|{rel}|{startLine}|{defType}|{idSuffix}";

                loadedDefs.Add(new RawDefRow(
                    key,
                    defType,
                    defName,
                    xmlName,
                    parentName,
                    isAbstract,
                    classAttr,
                    mayRequire,
                    mayRequireAnyOf,
                    label,
                    targetInfo.PackageId,
                    targetInfo.ModName,
                    rel,
                    full,
                    startLine,
                    startLine,
                    el.ToString()));

                if (DefInheritanceResolver.PassesMayRequire(el, activePackageIds))
                    activeDefCount++;
                else
                    gatedDefCount++;

                idx++;
            }
        }

        foreach (var (rel, full) in patchFiles)
        {
            string rawXml;
            try
            {
                rawXml = File.ReadAllText(full);
                var doc = XDocument.Parse(rawXml, LoadOptions.SetLineInfo);
                if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Patch", StringComparison.Ordinal))
                    continue;
            }
            catch (XmlException ex)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "invalid_patch_xml",
                    $"Invalid XML in '{rel}': {ex.Message}",
                    rel,
                    ex.LineNumber,
                    $"Fix the XML syntax error in '{rel}'."));
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "unreadable_patch_xml",
                    $"Could not read '{rel}': {ex.Message}",
                    rel));
                continue;
            }

            loadedPatches.Add(new DefPatchFileRow(
                $"{targetInfo.PackageId}|{rel}",
                targetInfo.PackageId,
                targetInfo.ModName,
                rel,
                full,
                rawXml));
        }

        return new ProfileDefScan(loadedDefs, loadedPatches, activeDefCount, gatedDefCount, xmlIssues);
    }

    internal static List<RawDefRow> CollectAllTargetModDefs(string modRoot, TargetModInfo targetInfo, string targetVersion)
    {
        var folders = new List<string>();
        var seenFolders = new HashSet<string>(StringComparer.Ordinal);

        void TryAddFolder(string fullPath)
        {
            if (!Directory.Exists(fullPath))
                return;
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
            if (seenFolders.Add(normalized))
                folders.Add(normalized);
        }

        try
        {
            var entries = LoadFolders.Read(modRoot);
            if (entries.Count > 0)
            {
                var versionPrefix = targetVersion + ".";
                var relevant = entries
                    .Where(e => e.Version.Equals(targetVersion, StringComparison.OrdinalIgnoreCase)
                        || e.Version.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase)
                        || e.Version.Equals("default", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var entry in relevant)
                {
                    var full = string.IsNullOrEmpty(entry.Path)
                        ? modRoot
                        : Path.Combine(modRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                    TryAddFolder(full);
                }
            }
        }
        catch (SubcoreException)
        {
        }

        TryAddFolder(modRoot);
        TryAddFolder(Path.Combine(modRoot, "Common"));
        TryAddFolder(Path.Combine(modRoot, targetVersion));

        var scan = ScanProfileDefsAndPatches(modRoot, folders, targetInfo, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return scan.LoadedDefs.ToList();
    }

    private static List<(string RelativePath, string FullPath)> CollectXmlFiles(
        string modRoot,
        IReadOnlyList<string> activeFullFolders,
        string subFolderName)
    {
        var files = new List<(string RelativePath, string FullPath)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var folder in activeFullFolders)
        {
            var subDir = FindSubdirIgnoreCase(folder, subFolderName);
            if (subDir is null || !Directory.Exists(subDir))
                continue;

            foreach (var file in Directory.EnumerateFiles(subDir, "*.xml", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                var full = Path.GetFullPath(file);
                if (!seen.Add(full))
                    continue;

                var rel = Path.GetRelativePath(modRoot, full).Replace('\\', '/');
                files.Add((rel, full));
            }
        }

        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        return files;
    }

    internal static string? FindSubdirIgnoreCase(string parentDir, string targetName)
    {
        if (!Directory.Exists(parentDir))
            return null;

        var direct = Path.Combine(parentDir, targetName);
        if (Directory.Exists(direct))
            return direct;

        return Directory.EnumerateDirectories(parentDir)
            .FirstOrDefault(d => Path.GetFileName(d).Equals(targetName, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ParsePackageIdList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();
    }

    internal static string? GetAttributeIgnoreCase(XElement element, string attributeName)
    {
        return element.Attributes()
            .FirstOrDefault(a => string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
            ?.Value;
    }

    internal static int? LineOf(XObject? node) =>
        node is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : null;

    internal static string ToRelativeOrOriginal(string modRoot, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        if (!Path.IsPathRooted(path))
            return path.Replace('\\', '/');

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(modRoot + Path.DirectorySeparatorChar, comparison)
            || string.Equals(full, modRoot, comparison))
        {
            return Path.GetRelativePath(modRoot, full).Replace('\\', '/');
        }

        return path.Replace('\\', '/');
    }
}
