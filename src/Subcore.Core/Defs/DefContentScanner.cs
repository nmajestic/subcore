using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Subcore.Core.Defs;

public sealed record ScannedXmlFile(
    string RelativePath,
    string FullPath);

public sealed record ScannedLanguageFile(
    string RelativePath,
    string FullPath,
    string Language,
    string Kind,
    string? DefType);

public sealed record ModContentFiles(
    string ModRoot,
    IReadOnlyList<string> ActiveFolders,
    IReadOnlyList<ScannedXmlFile> DefFiles,
    IReadOnlyList<ScannedXmlFile> PatchFiles,
    IReadOnlyList<ScannedLanguageFile> LanguageFiles);

/// <summary>
/// Resolves RimWorld 1.7 active content folders via <c>LoadFolders.xml</c> (including conditional
/// <c>IfModActive*</c> attributes) and collects Defs, Patches, and Language XML files.
/// </summary>
public static class DefContentScanner
{
    public static ModContentFiles Scan(
        string modRoot,
        IReadOnlySet<string> activePackageIds,
        string targetVersion = "1.7")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentNullException.ThrowIfNull(activePackageIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var activeFolders = ResolveActiveFolders(fullRoot, activePackageIds, targetVersion);

        var defFiles = new List<ScannedXmlFile>();
        var patchFiles = new List<ScannedXmlFile>();
        var languageFiles = new List<ScannedLanguageFile>();

        var seenDefPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenPatchPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenLangPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var folder in activeFolders)
        {
            CollectXmlFiles(fullRoot, FindSubdirIgnoreCase(folder, "Defs"), defFiles, seenDefPaths);
            CollectXmlFiles(fullRoot, FindSubdirIgnoreCase(folder, "Patches"), patchFiles, seenPatchPaths);
            CollectLanguageFiles(fullRoot, FindSubdirIgnoreCase(folder, "Languages"), languageFiles, seenLangPaths);
        }

        defFiles.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        patchFiles.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        languageFiles.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));

        return new ModContentFiles(fullRoot, activeFolders, defFiles, patchFiles, languageFiles);
    }

    public static IReadOnlyList<string> ResolveActiveFolders(
        string modRoot,
        IReadOnlySet<string> activePackageIds,
        string targetVersion = "1.7")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentNullException.ThrowIfNull(activePackageIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        if (!Directory.Exists(fullRoot))
            return [];

        var activeIds = new HashSet<string>(activePackageIds, StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string>();

        var loadFoldersFile = Directory.GetFiles(fullRoot)
            .FirstOrDefault(f => Path.GetFileName(f).Equals("LoadFolders.xml", StringComparison.OrdinalIgnoreCase));

        if (loadFoldersFile is not null)
        {
            TryAddLoadFoldersEntries(fullRoot, loadFoldersFile, activeIds, targetVersion, candidates);
        }
        else
        {
            candidates.Add(fullRoot);
            candidates.Add(Path.Combine(fullRoot, "Common"));
            candidates.Add(Path.Combine(fullRoot, targetVersion));
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            if (!Directory.Exists(candidate))
                continue;

            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (seen.Add(normalized))
                result.Add(normalized);
        }

        return result;
    }

    public static string ComputeContentHash(ModContentFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var sb = new StringBuilder();
        AppendFileEntries(sb, "D", files.DefFiles.Select(f => (f.RelativePath, f.FullPath)));
        AppendFileEntries(sb, "P", files.PatchFiles.Select(f => (f.RelativePath, f.FullPath)));
        AppendFileEntries(sb, "L", files.LanguageFiles.Select(f => (f.RelativePath, f.FullPath)));

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    private static void TryAddLoadFoldersEntries(
        string modRoot,
        string loadFoldersFile,
        HashSet<string> activeIds,
        string targetVersion,
        List<string> candidates)
    {
        XElement? root;
        try
        {
            root = XDocument.Load(loadFoldersFile).Root;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            root = null;
        }

        if (root is null)
        {
            AddFallbackFolders(modRoot, targetVersion, candidates);
            return;
        }

        var versionPrefix = targetVersion + ".";
        var versionSections = root.Elements()
            .Where(el =>
            {
                var name = el.Name.LocalName.TrimStart('v', 'V');
                return name.Equals(targetVersion, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        var selectedSections = versionSections;
        if (selectedSections.Count == 0)
        {
            selectedSections = root.Elements()
                .Where(el => el.Name.LocalName.Equals("default", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (selectedSections.Count == 0)
        {
            AddFallbackFolders(modRoot, targetVersion, candidates);
            return;
        }

        foreach (var section in selectedSections)
        {
            foreach (var li in section.Elements("li"))
            {
                if (!ConditionsMatch(li, activeIds))
                    continue;

                var rel = NormalizeRelativeFolder(li.Value);
                if (rel is null)
                    continue;

                var full = rel.Length == 0 ? modRoot : Path.Combine(modRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                candidates.Add(full);
            }
        }
    }

    private static void AddFallbackFolders(string modRoot, string targetVersion, List<string> candidates)
    {
        candidates.Add(Path.Combine(modRoot, "Common"));
        candidates.Add(Path.Combine(modRoot, targetVersion));
        candidates.Add(modRoot);
    }

    private static bool ConditionsMatch(XElement li, HashSet<string> activeIds)
    {
        var ifModActive = ParsePackageIdList(li.Attribute("IfModActive")?.Value);
        if (ifModActive.Count > 0 && !ifModActive.Any(activeIds.Contains))
            return false;

        var ifModActiveAll = ParsePackageIdList(li.Attribute("IfModActiveAll")?.Value);
        if (ifModActiveAll.Count > 0 && !ifModActiveAll.All(activeIds.Contains))
            return false;

        var ifModNotActive = ParsePackageIdList(li.Attribute("IfModNotActive")?.Value);
        if (ifModNotActive.Count > 0 && ifModNotActive.Any(activeIds.Contains))
            return false;

        var ifModNotActiveAll = ParsePackageIdList(li.Attribute("IfModNotActiveAll")?.Value);
        if (ifModNotActiveAll.Count > 0 && ifModNotActiveAll.All(activeIds.Contains))
            return false;

        return true;
    }

    private static List<string> ParsePackageIdList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static string? NormalizeRelativeFolder(string raw)
    {
        var parts = raw.Trim().Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var clean = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part == ".")
                continue;
            if (part == "..")
                return null;
            clean.Add(part);
        }

        return string.Join('/', clean);
    }

    private static void CollectXmlFiles(
        string modRoot,
        string? directory,
        List<ScannedXmlFile> output,
        HashSet<string> seenPaths)
    {
        if (directory is null || !Directory.Exists(directory))
            return;

        foreach (var file in Directory.EnumerateFiles(directory, "*.xml", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            var full = Path.GetFullPath(file);
            if (!seenPaths.Add(full))
                continue;

            var rel = ToPosixRelative(modRoot, full);
            output.Add(new ScannedXmlFile(rel, full));
        }
    }

    private static void CollectLanguageFiles(
        string modRoot,
        string? languagesDir,
        List<ScannedLanguageFile> output,
        HashSet<string> seenPaths)
    {
        if (languagesDir is null || !Directory.Exists(languagesDir))
            return;

        foreach (var langDir in Directory.EnumerateDirectories(languagesDir)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            var language = Path.GetFileName(langDir);
            if (string.IsNullOrWhiteSpace(language))
                continue;

            var keyedDir = FindSubdirIgnoreCase(langDir, "Keyed");
            if (keyedDir is not null)
            {
                foreach (var file in Directory.EnumerateFiles(keyedDir, "*.xml", SearchOption.AllDirectories)
                             .OrderBy(p => p, StringComparer.Ordinal))
                {
                    var full = Path.GetFullPath(file);
                    if (!seenPaths.Add(full))
                        continue;

                    output.Add(new ScannedLanguageFile(
                        ToPosixRelative(modRoot, full),
                        full,
                        language,
                        LanguageKeyKinds.Keyed,
                        null));
                }
            }

            var defInjectedDir = FindSubdirIgnoreCase(langDir, "DefInjected");
            if (defInjectedDir is not null)
            {
                foreach (var defTypeDir in Directory.EnumerateDirectories(defInjectedDir)
                             .OrderBy(p => p, StringComparer.Ordinal))
                {
                    var defType = Path.GetFileName(defTypeDir);
                    if (string.IsNullOrWhiteSpace(defType))
                        continue;

                    foreach (var file in Directory.EnumerateFiles(defTypeDir, "*.xml", SearchOption.AllDirectories)
                                 .OrderBy(p => p, StringComparer.Ordinal))
                    {
                        var full = Path.GetFullPath(file);
                        if (!seenPaths.Add(full))
                            continue;

                        output.Add(new ScannedLanguageFile(
                            ToPosixRelative(modRoot, full),
                            full,
                            language,
                            LanguageKeyKinds.DefInjected,
                            defType));
                    }
                }
            }
        }
    }

    private static string? FindSubdirIgnoreCase(string parentDir, string targetName)
    {
        if (!Directory.Exists(parentDir))
            return null;

        var direct = Path.Combine(parentDir, targetName);
        if (Directory.Exists(direct))
            return direct;

        return Directory.EnumerateDirectories(parentDir)
            .FirstOrDefault(d => Path.GetFileName(d).Equals(targetName, StringComparison.OrdinalIgnoreCase));
    }

    private static string ToPosixRelative(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static void AppendFileEntries(StringBuilder sb, string prefix, IEnumerable<(string RelativePath, string FullPath)> files)
    {
        foreach (var (rel, full) in files)
        {
            var info = new FileInfo(full);
            sb.Append(prefix)
              .Append('|')
              .Append(rel)
              .Append('|')
              .Append(info.Exists ? info.Length.ToString(CultureInfo.InvariantCulture) : "0")
              .Append('|')
              .Append(info.Exists ? info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) : "0")
              .Append('\n');
        }
    }
}
