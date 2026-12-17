using System.Text;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Core.Lint;

public static class ModLinter
{
    private static readonly string[] AreaOrder =
        ["about", "layout", "assemblies", "csharp", "performance", "defs", "patches", "harmony", "textures", "shaders", "translations", "docs"];

    public static ModLintReport Lint(string modRoot, ModLintOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        options ??= new ModLintOptions();

        var issues = new List<LintIssue>();
        var packageId = ModAboutLinter.CheckAbout(root, options, issues);

        ModRepo? mod = null;
        try
        {
            if (ModRepo.IsRepo(root))
                mod = ModRepo.Open(root);
        }
        catch (SubcoreException)
        {
        }

        var loadFolders = ModLayoutAndAssemblyLinter.ReadLoadFoldersSafe(root, issues);
        var activeFolders = ModLayoutAndAssemblyLinter.ResolveActive17Folders(root, loadFolders);

        ModLayoutAndAssemblyLinter.CheckLayout(root, mod, loadFolders, issues);
        ModLayoutAndAssemblyLinter.CheckAssemblies(root, mod, issues);
        RoslynModAnalyzer.Analyze(root, issues);
        ModDefsAndHarmonyLinter.CheckDefs(root, mod, packageId, activeFolders, options, issues);
        ModDefsAndHarmonyLinter.CheckPatches(root, mod, packageId, activeFolders, options, issues);
        ModDefsAndHarmonyLinter.CheckHarmony(root, packageId, options, issues);
        ModAssetLinter.CheckTextures(root, activeFolders, options, issues);
        ModAssetLinter.CheckShaders(root, mod, activeFolders, options, issues);
        ModTranslationLinter.CheckTranslations(root, activeFolders, options, issues);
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

    private static void CheckDocs(string root, ModLintOptions options, List<LintIssue> issues)
    {
        if (options.DocsChecker is null || !Directory.Exists(Path.Combine(root, "docs")))
            return;

        foreach (var issue in options.DocsChecker(root))
            issues.Add(issue.Area == "docs" ? issue : issue with { Area = "docs" });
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

    internal static IEnumerable<string> FindContentXmlFiles(string root, List<string> activeFolders, string contentFolder)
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

    internal static XDocument? TryLoadXml(string filePath)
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

    internal static bool IsInsideSourceBuildOutput(string relPath)
    {
        var parts = relPath.Split('/');
        return parts.Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || p.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    internal static string ToRelativeOrOriginal(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        var full = Path.GetFullPath(path);
        if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return Path.GetRelativePath(root, full).Replace('\\', '/');

        return path;
    }

    internal static int? LineOf(XObject? obj) =>
        obj is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : null;
}
