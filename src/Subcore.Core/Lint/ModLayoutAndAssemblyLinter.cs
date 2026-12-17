using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Mods;

namespace Subcore.Core.Lint;

internal static partial class ModLayoutAndAssemblyLinter
{
    private static readonly string[] DevFileExactNames = [".DS_Store", "Thumbs.db"];
    private static readonly string[] DevFileSuffixes = [".bak", ".orig", ".tmp", ".psd", ".xcf", ".blend", ".swp"];
    private static readonly string[] SourceFolders = ["Source", "Tests", "obj", "bin", "artifacts", "docs"];

    internal static List<LoadFolder> ReadLoadFoldersSafe(string root, List<LintIssue> issues)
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
                versionKeys.Add((versionStr, parsed, ModLinter.LineOf(versionEl)));

            foreach (var li in versionEl.Elements("li"))
            {
                var rawValue = li.Value.Trim();
                if (!ModLinter.TryResolveLoadFolder(root, rawValue, out var normalized, out var fullPath))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "layout",
                        "load_folder_traversal",
                        $"LoadFolders.xml entry '{rawValue}' escapes the mod root.",
                        rel,
                        ModLinter.LineOf(li),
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
                        ModLinter.LineOf(li),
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
                ModLinter.LineOf(rootEl),
                "Add a <v1.7> section to LoadFolders.xml."));
        }

        CheckVersionKeyOrdering(versionKeys, rel, issues);
        return result;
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

    internal static void CheckLayout(string root, ModRepo? mod, List<LoadFolder> loadFolders, List<LintIssue> issues)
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

    internal static void CheckAssemblies(string root, ModRepo? mod, List<LintIssue> issues)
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

    internal static List<string> ResolveActive17Folders(string root, List<LoadFolder> loadFolders)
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

    private static bool IsInsideSourceFolder(string relPath)
    {
        var first = relPath.Split('/')[0];
        return first.StartsWith('.') || SourceFolders.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^\d+\.\d+$")]
    private static partial Regex VersionFolderRegex();
}
