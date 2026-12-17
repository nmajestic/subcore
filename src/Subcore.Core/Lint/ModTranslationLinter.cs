using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Subcore.Core.Defs;

namespace Subcore.Core.Lint;

internal static partial class ModTranslationLinter
{
    internal static void CheckTranslations(string root, List<string> activeFolders, ModLintOptions options, List<LintIssue> issues)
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
                var doc = ModLinter.TryLoadXml(xml);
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
                if (ModLinter.IsInsideSourceBuildOutput(relCs))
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
                    var doc = ModLinter.TryLoadXml(xml);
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
                                ModLinter.LineOf(el),
                                $"Remove or update '{tag}' to match an existing defName."));
                        }
                    }
                }
            }
        }
    }

    private static HashSet<string> CollectModDefNames(string root, List<string> activeFolders)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var defFile in ModLinter.FindContentXmlFiles(root, activeFolders, "Defs"))
        {
            var doc = ModLinter.TryLoadXml(defFile);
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

    [GeneratedRegex(@"(?<![\$\+]\s*)(?<!\$)""(?<key>[^""\\]+)""\s*\.Translate\s*\(")]
    private static partial Regex TranslateLiteralRegex();
}
