using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Mods;
using Subcore.Core.Patching;

namespace Subcore.Core.Lint;

/// <summary>
/// Comprehensive static linter for RimWorld 1.7 mods covering metadata, layout, assemblies,
/// defs, patches, Harmony, textures, shaders, translations, and optional docs.
/// </summary>
public static partial class ModLinter
{
    private static readonly string[] PlaceholderTokens = ["TODO", "YourName", "your.mod.id", "REPLACE_ME"];
    private static readonly string[] CardinalSuffixes = ["_north", "_south", "_east", "_west"];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];
    private static readonly string[] DevFileExactNames = [".DS_Store", "Thumbs.db"];
    private static readonly string[] DevFileSuffixes = [".bak", ".orig", ".tmp", ".psd", ".xcf", ".blend", ".swp"];
    private static readonly string[] SourceFolders = ["Source", "Tests", "obj", "bin", "artifacts", "docs"];

    private static readonly string[] AreaOrder =
        ["about", "layout", "assemblies", "csharp", "performance", "defs", "patches", "harmony", "textures", "shaders", "translations", "docs"];

    public static ModLintReport Lint(string modRoot, ModLintOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        options ??= new ModLintOptions();

        var issues = new List<LintIssue>();
        var packageId = CheckAbout(root, options, issues);

        ModRepo? mod = null;
        try
        {
            if (ModRepo.IsRepo(root))
                mod = ModRepo.Open(root);
        }
        catch (SubcoreException)
        {
            // Reported by CheckAbout / CheckLayout.
        }

        var loadFolders = ReadLoadFoldersSafe(root, issues);
        var activeFolders = ResolveActive17Folders(root, loadFolders);

        CheckLayout(root, mod, loadFolders, issues);
        CheckAssemblies(root, mod, issues);
        RoslynModAnalyzer.Analyze(root, issues);
        CheckDefs(root, mod, packageId, activeFolders, options, issues);
        CheckPatches(root, mod, packageId, activeFolders, options, issues);
        CheckHarmony(root, packageId, options, issues);
        CheckTextures(root, activeFolders, options, issues);
        CheckShaders(root, mod, activeFolders, options, issues);
        CheckTranslations(root, activeFolders, options, issues);
        CheckDocs(root, options, issues);

        var sorted = issues
            .OrderBy(i => i.Severity)
            .ThenBy(i => AreaRank(i.Area))
            .ThenBy(i => i.Area, StringComparer.Ordinal)
            .ThenBy(i => i.File ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(i => i.Line ?? 0)
            .ThenBy(i => i.Code, StringComparer.Ordinal)
            .ToList();

        var errorCount = sorted.Count(i => i.Severity == LintSeverity.Error);
        var warningCount = sorted.Count(i => i.Severity == LintSeverity.Warning);
        var countsByArea = sorted
            .GroupBy(i => i.Area, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        return new ModLintReport(
            Ok: errorCount == 0,
            ModRoot: root,
            PackageId: packageId,
            ErrorCount: errorCount,
            WarningCount: warningCount,
            Issues: sorted,
            CountsByArea: countsByArea);
    }

    public static ModLintReport FilterReport(
        ModLintReport report,
        IReadOnlySet<string>? onlyAreas,
        IReadOnlySet<string>? skipAreas)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (onlyAreas is null && skipAreas is null)
            return report;

        var filtered = report.Issues
            .Where(i => onlyAreas is null || onlyAreas.Contains(i.Area))
            .Where(i => skipAreas is null || !skipAreas.Contains(i.Area))
            .ToList();

        var errorCount = filtered.Count(i => i.Severity == LintSeverity.Error);
        var warningCount = filtered.Count(i => i.Severity == LintSeverity.Warning);
        var countsByArea = filtered
            .GroupBy(i => i.Area, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        return report with
        {
            Ok = errorCount == 0,
            ErrorCount = errorCount,
            WarningCount = warningCount,
            Issues = filtered,
            CountsByArea = countsByArea,
        };
    }

    public static string FormatReport(ModLintReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var id = string.IsNullOrWhiteSpace(report.PackageId) ? Path.GetFileName(report.ModRoot) : report.PackageId;
        sb.AppendLine($"Lint {(report.Ok ? "PASSED" : "FAILED")}: {id} ({report.ErrorCount} errors, {report.WarningCount} warnings)");

        if (report.Issues.Count == 0)
            return sb.ToString().TrimEnd();

        var groups = report.Issues
            .GroupBy(i => i.Area, StringComparer.Ordinal)
            .OrderBy(g => g.Any(i => i.Severity == LintSeverity.Error) ? 0 : 1)
            .ThenBy(g => AreaRank(g.Key))
            .ThenBy(g => g.Key, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            sb.AppendLine($"[{group.Key}]");
            foreach (var issue in group.OrderBy(i => i.Severity).ThenBy(i => i.File ?? string.Empty, StringComparer.Ordinal).ThenBy(i => i.Line ?? 0))
            {
                var sev = issue.Severity == LintSeverity.Error ? "ERROR" : "WARN";
                var loc = issue.File is not null
                    ? issue.Line is int line ? $" ({issue.File}:{line})" : $" ({issue.File})"
                    : string.Empty;
                var hint = string.IsNullOrWhiteSpace(issue.FixHint) ? string.Empty : $" Fix: {issue.FixHint}";
                sb.AppendLine($"  {sev} {issue.Code}{loc}: {issue.Message}{hint}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static int AreaRank(string area)
    {
        var idx = Array.IndexOf(AreaOrder, area);
        return idx < 0 ? AreaOrder.Length : idx;
    }

    private static string CheckAbout(string root, ModLintOptions options, List<LintIssue> issues)
    {
        var aboutPath = Path.Combine(root, "About", "About.xml");
        const string relAbout = "About/About.xml";

        if (!File.Exists(aboutPath))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "about",
                "missing_about",
                "About/About.xml is missing.",
                relAbout,
                FixHint: "Create About/About.xml with <ModMetaData>, <packageId>, <name>, <author>, <supportedVersions>, and <description>."));
            return string.Empty;
        }

        XDocument doc;
        try
        {
            doc = XDocument.Load(aboutPath, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "about",
                "invalid_about_xml",
                $"About/About.xml is not valid XML: {ex.Message}",
                relAbout,
                ex.LineNumber,
                "Fix the XML syntax error in About/About.xml."));
            return string.Empty;
        }

        var meta = doc.Root;
        if (meta is null)
        {
            issues.Add(new LintIssue(LintSeverity.Error, "about", "empty_about", "About/About.xml has no root element.", relAbout));
            return string.Empty;
        }

        var packageId = meta.Element("packageId")?.Value.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(packageId))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "about",
                "missing_package_id",
                "About/About.xml is missing <packageId>.",
                relAbout,
                LineOf(meta),
                "Add <packageId>author.modname</packageId>."));
        }
        else if (!PackageIdRegex().IsMatch(packageId))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "about",
                "invalid_package_id",
                $"packageId '{packageId}' must match 'author.modname' (alphanumeric segments separated by dots).",
                relAbout,
                LineOf(meta.Element("packageId")),
                "Use a dot-separated alphanumeric packageId such as 'Author.MyMod'."));
        }
        else if (packageId.Equals("your.mod.id", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "about",
                "placeholder_package_id",
                "packageId is still set to the template placeholder 'your.mod.id'.",
                relAbout,
                LineOf(meta.Element("packageId")),
                "Replace 'your.mod.id' with your unique packageId."));
        }

        var versions = meta.Element("supportedVersions")?
            .Elements("li")
            .Select(li => li.Value.Trim())
            .Where(v => v.Length > 0)
            .ToList() ?? [];

        if (!versions.Any(v => v.Equals("1.7", StringComparison.Ordinal) || v.StartsWith("1.7.", StringComparison.Ordinal)))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "about",
                "missing_supported_version_1_7",
                "About/About.xml <supportedVersions> does not include 1.7.",
                relAbout,
                LineOf(meta.Element("supportedVersions") ?? meta),
                "Add <li>1.7</li> under <supportedVersions>."));
        }

        foreach (var field in new[] { "name", "author", "description" })
        {
            var el = meta.Element(field);
            var val = el?.Value.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(val))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "about",
                    $"missing_{field}",
                    $"About/About.xml is missing non-empty <{field}>.",
                    relAbout,
                    LineOf(el ?? meta),
                    $"Provide a non-empty <{field}> in About/About.xml."));
            }
            else if (ContainsPlaceholder(val))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "about",
                    "placeholder_text",
                    $"About/About.xml <{field}> contains template placeholder text.",
                    relAbout,
                    LineOf(el),
                    $"Replace placeholder text in <{field}>."));
            }
        }

        var depsEl = meta.Element("modDependencies");
        if (depsEl is not null)
        {
            HashSet<string>? installedPackages = null;
            if (!string.IsNullOrWhiteSpace(options.GameDir) && Directory.Exists(options.GameDir))
                installedPackages = CollectInstalledPackageIds(options.GameDir);

            foreach (var li in depsEl.Elements("li"))
            {
                var depId = li.Element("packageId")?.Value.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(depId))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "about",
                        "empty_dependency_package_id",
                        "An entry in <modDependencies> has an empty or missing <packageId>.",
                        relAbout,
                        LineOf(li),
                        "Set <packageId> on each <modDependencies>/<li> entry."));
                }
                else if (installedPackages is not null && !installedPackages.Contains(depId))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "about",
                        "missing_dependency",
                        $"Declared dependency '{depId}' is not installed under '{options.GameDir}'.",
                        relAbout,
                        LineOf(li),
                        $"Install '{depId}' or verify its packageId."));
                }
            }
        }

        return packageId;
    }

    private static List<LoadFolder> ReadLoadFoldersSafe(string root, List<LintIssue> issues)
    {
        var file = Directory.GetFiles(root)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase));
        if (file is null)
            return [];

        var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
        XDocument doc;
        try
        {
            doc = XDocument.Load(file, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "layout",
                "invalid_load_folders_xml",
                $"LoadFolders.xml is not valid XML: {ex.Message}",
                rel,
                ex.LineNumber,
                "Fix the XML syntax error in LoadFolders.xml."));
            return [];
        }

        var result = new List<LoadFolder>();
        var rootEl = doc.Root;
        if (rootEl is null)
            return result;

        var versionKeys = new List<(string Raw, Version Parsed, int? Line)>();
        foreach (var versionEl in rootEl.Elements())
        {
            var versionStr = versionEl.Name.LocalName.TrimStart('v');
            if (Version.TryParse(versionStr, out var parsed))
                versionKeys.Add((versionStr, parsed, LineOf(versionEl)));

            foreach (var li in versionEl.Elements("li"))
            {
                var rawValue = li.Value.Trim();
                if (!TryResolveLoadFolder(root, rawValue, out var normalized, out var fullPath))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "layout",
                        "load_folder_traversal",
                        $"LoadFolders.xml entry '{rawValue}' escapes the mod root.",
                        rel,
                        LineOf(li),
                        "Use a relative path inside the mod folder."));
                    continue;
                }

                if (normalized.Length > 0 && !Directory.Exists(fullPath))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "layout",
                        "missing_load_folder",
                        $"LoadFolders.xml references folder '{normalized}', which does not exist on disk.",
                        rel,
                        LineOf(li),
                        $"Create '{normalized}' or remove it from LoadFolders.xml."));
                }

                var conditional = li.Attributes().Any(a => a.Name.LocalName.StartsWith("If", StringComparison.Ordinal));
                result.Add(new LoadFolder(versionStr, normalized, conditional));
            }
        }

        if (!rootEl.Elements().Any(e => e.Name.LocalName.TrimStart('v').Equals("1.7", StringComparison.Ordinal)))
        {
            issues.Add(new LintIssue(
                LintSeverity.Warning,
                "layout",
                "missing_v1_7_load_folder",
                "LoadFolders.xml does not define a <v1.7> section.",
                rel,
                LineOf(rootEl),
                "Add a <v1.7> section to LoadFolders.xml."));
        }

        CheckVersionKeyOrdering(versionKeys, rel, issues);
        return result;
    }

    internal static bool TryResolveLoadFolder(
        string modRoot,
        string rawValue,
        out string normalized,
        out string fullPath)
    {
        var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var trimmed = rawValue.Trim();

        // RimWorld uses "/" (or empty / ".") in LoadFolders.xml to refer to the mod root itself.
        if (trimmed.Length == 0 || trimmed == "/" || trimmed == ".")
        {
            normalized = string.Empty;
            fullPath = canonicalRoot;
            return true;
        }

        var parts = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var isDriveRelative = trimmed.Length >= 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':';
        if (parts.Contains("..")
            || trimmed.StartsWith('/')
            || trimmed.StartsWith('\\')
            || Path.IsPathRooted(trimmed)
            || HostEnvironment.IsRootedPath(trimmed, isWindows: true)
            || isDriveRelative)
        {
            normalized = string.Empty;
            fullPath = string.Empty;
            return false;
        }

        var cleanParts = parts.Where(p => p != ".").ToList();
        normalized = string.Join('/', cleanParts);
        fullPath = normalized.Length == 0
            ? canonicalRoot
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(
                canonicalRoot,
                normalized.Replace('/', Path.DirectorySeparatorChar))));

        if (!IsPathWithinRoot(fullPath, canonicalRoot))
        {
            normalized = string.Empty;
            fullPath = string.Empty;
            return false;
        }

        if (Directory.Exists(fullPath)
            && !IsPathWithinRoot(ModInstaller.RealPath(fullPath), ModInstaller.RealPath(canonicalRoot)))
        {
            normalized = string.Empty;
            fullPath = string.Empty;
            return false;
        }

        return true;
    }

    internal static bool IsPathWithinRoot(string candidatePath, string rootPath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normalizedRoot = Path.TrimEndingDirectorySeparator(rootPath);
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(candidatePath);
        if (string.Equals(normalizedCandidate, normalizedRoot, comparison))
            return true;

        var prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(prefix, comparison);
    }

    private static void CheckVersionKeyOrdering(List<(string Raw, Version Parsed, int? Line)> versionKeys, string rel, List<LintIssue> issues)
    {
        for (var i = 1; i < versionKeys.Count; i++)
        {
            if (versionKeys[i].Parsed < versionKeys[i - 1].Parsed)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "layout",
                    "version_key_ordering",
                    $"LoadFolders.xml version '<v{versionKeys[i].Raw}>' appears after '<v{versionKeys[i - 1].Raw}>' out of numeric order.",
                    rel,
                    versionKeys[i].Line,
                    "Order version sections in ascending numeric order."));
                break;
            }
        }

        for (var i = 0; i < versionKeys.Count; i++)
        {
            for (var j = i + 1; j < versionKeys.Count; j++)
            {
                var numCmp = Math.Sign(versionKeys[i].Parsed.CompareTo(versionKeys[j].Parsed));
                var lexCmp = Math.Sign(string.Compare(versionKeys[i].Raw, versionKeys[j].Raw, StringComparison.Ordinal));
                if (numCmp != 0 && lexCmp != 0 && numCmp != lexCmp)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "layout",
                        "lexicographic_version_pitfall",
                        $"LoadFolders.xml mixes '{versionKeys[i].Raw}' and '{versionKeys[j].Raw}', whose lexicographic order differs from numeric version order.",
                        rel,
                        versionKeys[j].Line,
                        "Be aware that string-sorted version keys place '1.10' before '1.9'."));
                    return;
                }
            }
        }
    }

    private static void CheckLayout(string root, ModRepo? mod, List<LoadFolder> loadFolders, List<LintIssue> issues)
    {
        if (mod is not null)
        {
            try
            {
                var files = PlayerFiles.List(mod);
                foreach (var warning in AssemblyHygiene.Warnings(mod, files))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "layout",
                        "assembly_layout",
                        warning,
                        FixHint: "Place compiled mod DLLs under 1.7/Assemblies/."));
                }
            }
            catch (SubcoreException)
            {
                // Already reported by ReadLoadFoldersSafe.
            }
        }
        else
        {
            foreach (var folder in new[] { "Assemblies", "Common/Assemblies" })
            {
                var full = Path.Combine(root, folder);
                if (!Directory.Exists(full))
                    continue;

                foreach (var dll in Directory.GetFiles(full, "*.dll", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(root, dll).Replace('\\', '/');
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "layout",
                        "assembly_layout",
                        $"{rel} loads for every game version. Build to 1.7/Assemblies instead.",
                        rel,
                        FixHint: "Move or build the assembly to 1.7/Assemblies/."));
                }
            }
        }

        foreach (var dir in EnumerateDeployableDirectories(root, loadFolders))
        {
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (IsInsideSourceFolder(rel))
                    continue;

                var name = Path.GetFileName(file);
                if (name.Equals(".gitkeep", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (DevFileExactNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                    || DevFileSuffixes.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "layout",
                        "leftover_dev_file",
                        $"Leftover dev/editor file '{rel}' found in deployable mod folder.",
                        rel,
                        FixHint: "Remove temporary/source-art files from deployable folders."));
                }
            }
        }
    }

    private static void CheckAssemblies(string root, ModRepo? mod, List<LintIssue> issues)
    {
        if (mod is not null)
        {
            try
            {
                var files = PlayerFiles.List(mod);
                foreach (var err in AssemblyHygiene.Errors(files))
                {
                    var rel = err.Split(' ', 2)[0];
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "assemblies",
                        "forbidden_assembly",
                        err,
                        rel,
                        FixHint: "Set <Private>false</Private> (or ExcludeAssets=runtime) on game/Harmony/system references."));
                }
            }
            catch (SubcoreException)
            {
                // Already reported by ReadLoadFoldersSafe.
            }
        }

        foreach (var assembliesDir in FindAssembliesDirectories(root))
        {
            foreach (var file in Directory.GetFiles(assembliesDir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                {
                    var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "assemblies",
                        "debug_symbol_file",
                        $"'{rel}' is a build artifact that does not need to ship in Assemblies/.",
                        rel,
                        FixHint: "Exclude .pdb and .deps.json from shipped Assemblies/ folders."));
                }
            }
        }
    }

    private static void CheckDefs(
        string root,
        ModRepo? mod,
        string packageId,
        List<string> activeFolders,
        ModLintOptions options,
        List<LintIssue> issues)
    {
        foreach (var file in FindContentXmlFiles(root, activeFolders, "Defs"))
            ValidateXmlWellFormed(root, file, "defs", "invalid_def_xml", issues);

        if (options.DefDatabase is null || options.SourceIndex is null)
            return;

        var report = DefQueryService.CheckDefs(
            options.DefDatabase,
            options.SourceIndex,
            string.IsNullOrWhiteSpace(packageId) ? null : packageId,
            root,
            options.IncludeMods);

        foreach (var group in report.Files)
        {
            foreach (var err in group.Errors)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "defs",
                    err.Code,
                    err.Message,
                    ToRelativeOrOriginal(root, err.File),
                    err.Line > 0 ? err.Line : null,
                    err.Fix));
            }

            foreach (var warn in group.Warnings)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "defs",
                    warn.Code,
                    warn.Message,
                    ToRelativeOrOriginal(root, warn.File),
                    warn.Line > 0 ? warn.Line : null,
                    warn.Fix));
            }
        }
    }

    private static void CheckPatches(
        string root,
        ModRepo? mod,
        string packageId,
        List<string> activeFolders,
        ModLintOptions options,
        List<LintIssue> issues)
    {
        foreach (var file in FindContentXmlFiles(root, activeFolders, "Patches"))
            ValidateXmlWellFormed(root, file, "patches", "invalid_patch_xml", issues);

        if (options.DefDatabase is null)
            return;

        var engine = options.PatchApplicator as PatchEngine ?? new PatchEngine();
        var modName = mod?.Name ?? (string.IsNullOrWhiteSpace(packageId) ? Path.GetFileName(root) : packageId);
        var report = DefQueryService.TestPatches(
            options.DefDatabase,
            engine,
            string.IsNullOrWhiteSpace(packageId) ? null : packageId,
            modName,
            root,
            singlePatchFilePath: null,
            includeMods: options.IncludeMods);

        foreach (var fileReport in report.Files)
        {
            var rel = ToRelativeOrOriginal(root, fileReport.SourceFile);
            foreach (var warn in fileReport.Warnings)
            {
                issues.Add(new LintIssue(LintSeverity.Warning, "patches", "patch_warning", warn, rel));
            }

            foreach (var op in fileReport.Operations)
            {
                if (op.Status == PatchOperationStatus.Failed)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "patches",
                        "patch_operation_failed",
                        $"{op.OperationType} (op #{op.OperationIndex}) failed for xpath '{op.XPath}'.",
                        rel,
                        FixHint: "Verify the XPath matches target defs."));
                }
                else if (op.Status == PatchOperationStatus.Unsupported)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "patches",
                        "patch_operation_unsupported",
                        $"{op.OperationType} (op #{op.OperationIndex}) is not supported by dry-run.",
                        rel));
                }

                foreach (var warn in op.Warnings)
                {
                    issues.Add(new LintIssue(LintSeverity.Warning, "patches", "patch_operation_warning", warn, rel));
                }
            }
        }
    }

    private static void CheckHarmony(string root, string packageId, ModLintOptions options, List<LintIssue> issues)
    {
        if (options.SourceIndex is null)
            return;

        var report = HarmonyPatchChecker.CheckMod(
            options.SourceIndex,
            root,
            options.GameDir,
            string.IsNullOrWhiteSpace(packageId) ? null : packageId);

        foreach (var warn in report.ScanWarnings)
            issues.Add(new LintIssue(LintSeverity.Warning, "harmony", "harmony_scan_warning", warn));

        foreach (var obsolete in report.ObsoleteApiCalls)
        {
            issues.Add(new LintIssue(
                LintSeverity.Warning,
                "harmony",
                "obsolete_harmony_api",
                $"{obsolete.CallerMethodId} calls obsolete Harmony API '{obsolete.CalledApi}'.",
                obsolete.AssemblyName,
                FixHint: obsolete.Recommendation));
        }

        foreach (var item in report.Items)
        {
            var asmRel = ToRelativeOrOriginal(root, item.Patch.AssemblyPath);
            foreach (var err in item.Errors)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "harmony",
                    "harmony_patch_error",
                    $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {err}",
                    asmRel));
            }

            foreach (var warn in item.Warnings)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "harmony",
                    "harmony_patch_warning",
                    $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {warn}",
                    asmRel));
            }
        }
    }

    private static void CheckTextures(string root, List<string> activeFolders, ModLintOptions options, List<LintIssue> issues)
    {
        var modTextureIndex = new AssetArchiveIndex();
        var textureFiles = new List<(string FullPath, string RelFromRoot, string RelFromTextures)>();

        foreach (var folder in activeFolders)
        {
            var texDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Textures")
                : Path.Combine(root, folder, "Textures");
            if (!Directory.Exists(texDir))
                continue;

            modTextureIndex.AddTexturesDirectory(texDir);
            foreach (var file in Directory.GetFiles(texDir, "*.*", SearchOption.AllDirectories))
            {
                if (!ImageExtensions.Any(ext => file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var relFromRoot = Path.GetRelativePath(root, file).Replace('\\', '/');
                var relFromTextures = Path.GetRelativePath(texDir, file).Replace('\\', '/');
                textureFiles.Add((file, relFromRoot, relFromTextures));
            }
        }

        foreach (var (fullPath, relFromRoot, _) in textureFiles)
        {
            var info = new FileInfo(fullPath);
            if (info.Length == 0)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "textures",
                    "empty_texture",
                    $"Texture '{relFromRoot}' is a 0-byte file.",
                    relFromRoot,
                    FixHint: "Replace or remove the empty texture file."));
                continue;
            }

            if (fullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && TryReadPngDimensions(fullPath, out var width, out var height)
                && (width > 4096 || height > 4096))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "textures",
                    "oversized_texture",
                    $"Texture '{relFromRoot}' is {width}x{height}px (exceeds 4096px).",
                    relFromRoot,
                    FixHint: "Resize the texture to 4096px or smaller."));
            }

            var stem = Path.GetFileNameWithoutExtension(fullPath);
            if (stem.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
            {
                var baseStem = stem[..^2];
                var dir = Path.GetDirectoryName(fullPath)!;
                var hasBase = ImageExtensions.Any(ext => File.Exists(Path.Combine(dir, baseStem + ext)));
                if (!hasBase)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "textures",
                        "orphan_mask_texture",
                        $"Mask texture '{relFromRoot}' has no matching base texture '{baseStem}'.",
                        relFromRoot,
                        FixHint: $"Add '{baseStem}.png' or remove the orphan '_m' mask."));
                }
            }
        }

        AssetArchiveIndex? gameIndex = null;
        if (!string.IsNullOrWhiteSpace(options.GameDir) && Directory.Exists(options.GameDir))
            gameIndex = AssetArchiveIndex.FromGameDir(options.GameDir);

        var usedTexPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var defFile in FindContentXmlFiles(root, activeFolders, "Defs"))
        {
            XDocument? doc = TryLoadXml(defFile);
            if (doc?.Root is null)
                continue;

            var relDef = Path.GetRelativePath(root, defFile).Replace('\\', '/');
            foreach (var el in doc.Root.Descendants())
            {
                var name = el.Name.LocalName;
                if (name is not ("texPath" or "iconPath" or "uiIconPath"))
                    continue;

                var texPath = el.Value.Trim();
                if (string.IsNullOrWhiteSpace(texPath))
                    continue;

                var normalized = NormalizeTexPath(texPath);
                usedTexPaths.Add(normalized);

                var graphicClass = el.Parent?.Element("graphicClass")?.Value.Trim();
                if (string.Equals(graphicClass, "Graphic_Multi", StringComparison.OrdinalIgnoreCase)
                    && modTextureIndex.HasTexture(normalized))
                {
                    var missingDirs = CardinalSuffixes
                        .Where(suffix => !HasExactModTexture(textureFiles, normalized + suffix))
                        .ToList();
                    if (missingDirs.Count > 0)
                    {
                        issues.Add(new LintIssue(
                            LintSeverity.Warning,
                            "textures",
                            "missing_cardinal_texture",
                            $"Graphic_Multi '{texPath}' is missing cardinal texture(s): {string.Join(", ", missingDirs)}.",
                            relDef,
                            LineOf(el),
                            $"Add {string.Join(", ", missingDirs)} variants for '{texPath}'."));
                    }
                }

                if (gameIndex is not null && !modTextureIndex.HasTexture(normalized) && !gameIndex.HasTexture(normalized))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "textures",
                        "missing_texture",
                        $"Referenced texture '{texPath}' was not found in mod Textures/ or game assets.",
                        relDef,
                        LineOf(el),
                        $"Add '{texPath}.png' under Textures/ or fix the <{name}> path."));
                }
            }
        }

        foreach (var patchFile in FindContentXmlFiles(root, activeFolders, "Patches"))
        {
            XDocument? doc = TryLoadXml(patchFile);
            if (doc?.Root is null)
                continue;

            foreach (var el in doc.Root.Descendants())
            {
                if (el.Name.LocalName is "texPath" or "iconPath" or "uiIconPath")
                {
                    var val = el.Value.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                        usedTexPaths.Add(NormalizeTexPath(val));
                }
            }
        }

        var csharpLiterals = CollectCSharpStringLiterals(root);
        foreach (var (_, relFromRoot, relFromTextures) in textureFiles)
        {
            if (relFromTextures.StartsWith("UI/", StringComparison.OrdinalIgnoreCase))
                continue;

            var noExt = StripImageExtension(relFromTextures);
            if (IsTextureReferenced(noExt, usedTexPaths, csharpLiterals))
                continue;

            issues.Add(new LintIssue(
                LintSeverity.Warning,
                "textures",
                "unused_texture",
                $"Texture '{relFromRoot}' is not referenced by any mod Def or C# string literal.",
                relFromRoot,
                FixHint: "Reference the texture in a Def/C# file or remove it if unused."));
        }
    }

    private static void CheckShaders(
        string root,
        ModRepo? mod,
        List<string> activeFolders,
        ModLintOptions options,
        List<LintIssue> issues)
    {
        if (!options.CheckShaders)
            return;

        if (mod is not null && ToolRunner.Find("glslangValidator") is not null)
        {
            Func<string?>? findGameShaders = !string.IsNullOrWhiteSpace(options.GameDir)
                ? () =>
                {
                    var dir = Path.Combine(options.GameDir, "Data", "Core", "Shaders");
                    return Directory.Exists(dir) ? dir : null;
                }
            : null;

            try
            {
                var result = ShaderCheck.Run(mod, new ToolRunner(capture: true), findGameShaders, required: false);
                foreach (var warn in result.Warnings)
                    issues.Add(new LintIssue(LintSeverity.Warning, "shaders", "shader_warning", warn));

                if (result.Status == StepStatus.Failed && !string.IsNullOrWhiteSpace(result.Output))
                    issues.Add(new LintIssue(LintSeverity.Error, "shaders", "shader_compile_error", result.Output));
            }
            catch (SubcoreException)
            {
                // Already reported by ReadLoadFoldersSafe.
            }
        }

        var modShaderFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in activeFolders)
        {
            var shaderDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Shaders")
                : Path.Combine(root, folder, "Shaders");
            if (!Directory.Exists(shaderDir))
                continue;

            foreach (var file in Directory.GetFiles(shaderDir, "*.*", SearchOption.AllDirectories))
                modShaderFiles.Add(Path.GetRelativePath(shaderDir, file).Replace('\\', '/'));
        }

        var gameShaderDir = !string.IsNullOrWhiteSpace(options.GameDir)
            ? Path.Combine(options.GameDir, "Data", "Core", "Shaders")
            : null;

        foreach (var defFile in FindContentXmlFiles(root, activeFolders, "Defs"))
        {
            var doc = TryLoadXml(defFile);
            if (doc?.Root is null)
                continue;

            var relDef = Path.GetRelativePath(root, defFile).Replace('\\', '/');
            foreach (var shaderDef in doc.Root.Elements("ShaderTypeDef"))
            {
                var pathEl = shaderDef.Element("shaderPath");
                var shaderPath = pathEl?.Value.Trim();
                if (string.IsNullOrWhiteSpace(shaderPath))
                    continue;

                var normalized = shaderPath.Replace('\\', '/').Trim('/');
                var inMod = modShaderFiles.Any(f => f.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                    || StripShaderExtension(f).Equals(normalized, StringComparison.OrdinalIgnoreCase));
                var inGame = gameShaderDir is not null && Directory.Exists(gameShaderDir)
                    && (File.Exists(Path.Combine(gameShaderDir, normalized))
                        || Directory.GetFiles(gameShaderDir, Path.GetFileName(normalized) + ".*", SearchOption.AllDirectories).Length > 0);

                if (!inMod && !inGame && !string.IsNullOrWhiteSpace(options.GameDir))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "shaders",
                        "missing_shader",
                        $"ShaderTypeDef references missing shader '{shaderPath}'.",
                        relDef,
                        LineOf(pathEl),
                        $"Add the shader under Shaders/{normalized}."));
                }
            }
        }
    }

    private static void CheckTranslations(string root, List<string> activeFolders, ModLintOptions options, List<LintIssue> issues)
    {
        var englishKeyedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in activeFolders)
        {
            var keyedDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Languages", "English", "Keyed")
                : Path.Combine(root, folder, "Languages", "English", "Keyed");
            if (!Directory.Exists(keyedDir))
                continue;

            foreach (var xml in Directory.GetFiles(keyedDir, "*.xml", SearchOption.AllDirectories))
            {
                var doc = TryLoadXml(xml);
                if (doc?.Root is null)
                    continue;

                foreach (var el in doc.Root.Elements())
                    englishKeyedKeys.Add(el.Name.LocalName);
            }
        }

        var sourceDir = Path.Combine(root, "Source");
        if (Directory.Exists(sourceDir))
        {
            foreach (var csFile in Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
            {
                var relCs = Path.GetRelativePath(root, csFile).Replace('\\', '/');
                if (IsInsideSourceBuildOutput(relCs))
                    continue;

                var lines = File.ReadAllLines(csFile);
                for (var i = 0; i < lines.Length; i++)
                {
                    foreach (Match match in TranslateLiteralRegex().Matches(lines[i]))
                    {
                        var key = match.Groups["key"].Value;
                        if (!englishKeyedKeys.Contains(key))
                        {
                            issues.Add(new LintIssue(
                                LintSeverity.Warning,
                                "translations",
                                "missing_translation_key",
                                $"Translation key '{key}' used in .Translate() is missing from Languages/English/Keyed/.",
                                relCs,
                                i + 1,
                                $"Add <{key}>...</{key}> to Languages/English/Keyed/."));
                        }
                    }
                }
            }
        }

        var knownDefNames = CollectModDefNames(root, activeFolders);
        if (options.DefDatabase is not null)
            AddDatabaseDefNames(options.DefDatabase, knownDefNames);

        foreach (var folder in activeFolders)
        {
            var langDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Languages")
                : Path.Combine(root, folder, "Languages");
            if (!Directory.Exists(langDir))
                continue;

            foreach (var defInjectedDir in Directory.GetDirectories(langDir)
                .Select(d => Path.Combine(d, "DefInjected"))
                .Where(Directory.Exists))
            {
                foreach (var xml in Directory.GetFiles(defInjectedDir, "*.xml", SearchOption.AllDirectories))
                {
                    var doc = TryLoadXml(xml);
                    if (doc?.Root is null)
                        continue;

                    var relXml = Path.GetRelativePath(root, xml).Replace('\\', '/');
                    foreach (var el in doc.Root.Elements())
                    {
                        var tag = el.Name.LocalName;
                        if (tag.Equals("rep", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var dot = tag.IndexOf('.');
                        if (dot <= 0)
                            continue;

                        var targetDefName = tag[..dot];
                        if (!knownDefNames.Contains(targetDefName))
                        {
                            issues.Add(new LintIssue(
                                LintSeverity.Warning,
                                "translations",
                                "stale_def_injected",
                                $"DefInjected entry '{tag}' targets unknown defName '{targetDefName}'.",
                                relXml,
                                LineOf(el),
                                $"Remove or update '{tag}' to match an existing defName."));
                        }
                    }
                }
            }
        }
    }

    private static void CheckDocs(string root, ModLintOptions options, List<LintIssue> issues)
    {
        if (options.DocsChecker is null || !Directory.Exists(Path.Combine(root, "docs")))
            return;

        foreach (var issue in options.DocsChecker(root))
            issues.Add(issue.Area == "docs" ? issue : issue with { Area = "docs" });
    }

    private static List<string> ResolveActive17Folders(string root, List<LoadFolder> loadFolders)
    {
        var v17 = loadFolders.Where(f => f.Version == "1.7").Select(f => f.Path).Distinct(StringComparer.Ordinal).ToList();
        if (v17.Count > 0)
            return v17;

        var defaults = new List<string> { "" };
        if (Directory.Exists(Path.Combine(root, "Common")))
            defaults.Add("Common");
        if (Directory.Exists(Path.Combine(root, "1.7")))
            defaults.Add("1.7");
        return defaults;
    }

    private static IEnumerable<string> EnumerateDeployableDirectories(string root, List<LoadFolder> loadFolders)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal)
        {
            "About", "Assemblies", "Defs", "Languages", "Patches", "Shaders", "Sounds", "Textures", "Common",
        };

        foreach (var dir in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(dir);
            if (VersionFolderRegex().IsMatch(name))
                candidates.Add(name);
        }

        foreach (var lf in loadFolders)
        {
            if (lf.Path.Length > 0)
                candidates.Add(lf.Path);
        }

        foreach (var rel in candidates)
        {
            if (IsInsideSourceFolder(rel))
                continue;
            var full = Path.Combine(root, rel);
            if (Directory.Exists(full))
                yield return full;
        }
    }

    private static IEnumerable<string> FindAssembliesDirectories(string root)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootAsm = Path.Combine(root, "Assemblies");
        if (Directory.Exists(rootAsm))
            candidates.Add(rootAsm);

        var commonAsm = Path.Combine(root, "Common", "Assemblies");
        if (Directory.Exists(commonAsm))
            candidates.Add(commonAsm);

        foreach (var dir in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.') || SourceFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;

            var subAsm = Path.Combine(dir, "Assemblies");
            if (Directory.Exists(subAsm))
                candidates.Add(subAsm);
        }

        return candidates;
    }

    private static IEnumerable<string> FindContentXmlFiles(string root, List<string> activeFolders, string contentFolder)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in activeFolders)
        {
            var dir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, contentFolder)
                : Path.Combine(root, folder, contentFolder);
            if (!Directory.Exists(dir))
                continue;

            foreach (var file in Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories))
            {
                if (seen.Add(file))
                    yield return file;
            }
        }
    }

    private static void ValidateXmlWellFormed(string root, string filePath, string area, string code, List<LintIssue> issues)
    {
        try
        {
            XDocument.Load(filePath, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            var rel = Path.GetRelativePath(root, filePath).Replace('\\', '/');
            issues.Add(new LintIssue(
                LintSeverity.Error,
                area,
                code,
                $"Malformed XML in '{rel}': {ex.Message}",
                rel,
                ex.LineNumber,
                "Fix the XML syntax error."));
        }
    }

    private static XDocument? TryLoadXml(string filePath)
    {
        try
        {
            return XDocument.Load(filePath, LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static HashSet<string> CollectInstalledPackageIds(string gameDir)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var subRoot in new[] { Path.Combine(gameDir, "Data"), Path.Combine(gameDir, "Mods") })
        {
            if (!Directory.Exists(subRoot))
                continue;

            foreach (var dir in Directory.GetDirectories(subRoot))
            {
                var about = Path.Combine(dir, "About", "About.xml");
                if (!File.Exists(about))
                    continue;

                var doc = TryLoadXml(about);
                var pkg = doc?.Root?.Element("packageId")?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(pkg))
                    result.Add(pkg);
            }
        }

        return result;
    }

    private static HashSet<string> CollectModDefNames(string root, List<string> activeFolders)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var defFile in FindContentXmlFiles(root, activeFolders, "Defs"))
        {
            var doc = TryLoadXml(defFile);
            if (doc?.Root is null)
                continue;

            foreach (var defEl in doc.Root.Elements())
            {
                var defName = defEl.Element("defName")?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(defName))
                    names.Add(defName);
            }
        }

        return names;
    }

    private static void AddDatabaseDefNames(DefDatabaseHandle handle, HashSet<string> target)
    {
        foreach (var dbPath in new[] { handle.GameDefsDbPath, handle.ModsDefsDbPath })
        {
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
                continue;

            using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT def_name FROM defs WHERE def_name IS NOT NULL";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(name))
                    target.Add(name);
            }
        }
    }

    private static HashSet<string> CollectCSharpStringLiterals(string root)
    {
        var literals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceDir = Path.Combine(root, "Source");
        if (!Directory.Exists(sourceDir))
            return literals;

        foreach (var cs in Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, cs).Replace('\\', '/');
            if (IsInsideSourceBuildOutput(rel))
                continue;

            var text = File.ReadAllText(cs);
            foreach (Match m in CSharpStringLiteralRegex().Matches(text))
                literals.Add(NormalizeTexPath(m.Groups["lit"].Value));
        }

        return literals;
    }

    private static bool IsTextureReferenced(
        string noExtTexPath,
        HashSet<string> usedTexPaths,
        HashSet<string> csharpLiterals)
    {
        if (IsDirectOrFolderMatch(noExtTexPath, usedTexPaths) || IsDirectOrFolderMatch(noExtTexPath, csharpLiterals))
            return true;

        if (noExtTexPath.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
        {
            var withoutMask = noExtTexPath[..^2];
            if (IsDirectOrFolderMatch(withoutMask, usedTexPaths) || IsDirectOrFolderMatch(withoutMask, csharpLiterals))
                return true;
        }

        foreach (var suffix in CardinalSuffixes)
        {
            if (noExtTexPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var withoutDir = noExtTexPath[..^suffix.Length];
                if (IsDirectOrFolderMatch(withoutDir, usedTexPaths) || IsDirectOrFolderMatch(withoutDir, csharpLiterals))
                    return true;
            }
            else if (noExtTexPath.EndsWith(suffix + "_m", StringComparison.OrdinalIgnoreCase))
            {
                var withoutDirAndMask = noExtTexPath[..^(suffix.Length + 2)];
                if (IsDirectOrFolderMatch(withoutDirAndMask, usedTexPaths) || IsDirectOrFolderMatch(withoutDirAndMask, csharpLiterals))
                    return true;
            }
        }

        return false;
    }

    private static bool IsDirectOrFolderMatch(string path, HashSet<string> refs)
    {
        if (refs.Contains(path))
            return true;

        var idx = path.LastIndexOf('/');
        while (idx > 0)
        {
            var folder = path[..idx];
            if (refs.Contains(folder))
                return true;
            idx = folder.LastIndexOf('/');
        }

        return false;
    }

    private static bool HasExactModTexture(
        List<(string FullPath, string RelFromRoot, string RelFromTextures)> textureFiles,
        string expectedNoExt)
    {
        return textureFiles.Any(t => StripImageExtension(t.RelFromTextures).Equals(expectedNoExt, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryReadPngDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length < 24)
            return false;

        Span<byte> header = stackalloc byte[24];
        fs.ReadExactly(header);

        // PNG signature: 89 50 4E 47 0D 0A 1A 0A, followed by IHDR length and "IHDR".
        if (header[0] != 0x89 || header[1] != 0x50 || header[2] != 0x4E || header[3] != 0x47
            || header[12] != (byte)'I' || header[13] != (byte)'H' || header[14] != (byte)'D' || header[15] != (byte)'R')
        {
            return false;
        }

        width = (int)BinaryPrimitives.ReadUInt32BigEndian(header.Slice(16, 4));
        height = (int)BinaryPrimitives.ReadUInt32BigEndian(header.Slice(20, 4));
        return true;
    }

    private static bool ContainsPlaceholder(string value) =>
        PlaceholderTokens.Any(token => value.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static bool IsInsideSourceFolder(string relPath)
    {
        var first = relPath.Split('/')[0];
        return first.StartsWith('.') || SourceFolders.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsInsideSourceBuildOutput(string relPath)
    {
        var parts = relPath.Split('/');
        return parts.Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || p.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeTexPath(string texPath)
    {
        var normalized = texPath.Replace('\\', '/').Trim('/');
        if (normalized.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["Textures/".Length..];

        return StripImageExtension(normalized);
    }

    private static string StripImageExtension(string path)
    {
        foreach (var ext in ImageExtensions)
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return path[..^ext.Length];
        }

        return path;
    }

    private static string StripShaderExtension(string path)
    {
        foreach (var ext in new[] { ".vert.glsl", ".frag.glsl", ".comp.glsl", ".glsl", ".vert", ".frag", ".comp" })
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return path[..^ext.Length];
        }

        return path;
    }

    private static string ToRelativeOrOriginal(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        var full = Path.GetFullPath(path);
        if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return Path.GetRelativePath(root, full).Replace('\\', '/');

        return path;
    }

    private static int? LineOf(XObject? obj) =>
        obj is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : null;

    [GeneratedRegex(@"^[a-zA-Z0-9]+(\.[a-zA-Z0-9]+)+$")]
    private static partial Regex PackageIdRegex();

    [GeneratedRegex(@"^\d+\.\d+$")]
    private static partial Regex VersionFolderRegex();

    [GeneratedRegex(@"(?<![\$\+]\s*)(?<!\$)""(?<key>[^""\\]+)""\s*\.Translate\s*\(")]
    private static partial Regex TranslateLiteralRegex();

    [GeneratedRegex(@"""(?<lit>[^""\\]*(?:\\.[^""\\]*)*)""")]
    private static partial Regex CSharpStringLiteralRegex();
}
