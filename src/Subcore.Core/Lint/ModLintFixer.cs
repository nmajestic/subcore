using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Subcore.Core.Mods;

namespace Subcore.Core.Lint;

/// <summary>
/// Safe, deterministic auto-fixer for common RimWorld 1.7 mod lint issues.
/// Applies only low-risk, reversible fixes and re-runs <see cref="ModLinter"/> to report the exact delta.
/// </summary>
public static class ModLintFixer
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] RootContentFolders =
        ["Defs", "Patches", "Textures", "Languages", "Sounds", "Shaders", "Assemblies"];

    private static readonly CSharpParseOptions ParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    public static ModLintFixReport Fix(
        string modRoot,
        ModLintOptions? options = null,
        IReadOnlySet<string>? onlyAreas = null,
        IReadOnlySet<string>? skipAreas = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));

        var initial = ModLinter.FilterReport(ModLinter.Lint(root, options), onlyAreas, skipAreas);
        var applied = new List<AppliedLintFix>();

        if (IsAreaEnabled("about", onlyAreas, skipAreas))
            EnsureAboutSupports17(root, applied);

        if (IsAreaEnabled("assemblies", onlyAreas, skipAreas))
            RemoveShippedPdbFiles(root, applied);

        var scaffolded17Translations = false;
        if (IsAreaEnabled("translations", onlyAreas, skipAreas))
            scaffolded17Translations = ScaffoldMissingKeyedTranslations(root, applied);

        if (IsAreaEnabled("layout", onlyAreas, skipAreas))
            EnsureLoadFoldersHasV17(root, ensure17Entry: scaffolded17Translations, applied);

        var remaining = ModLinter.FilterReport(ModLinter.Lint(root, options), onlyAreas, skipAreas);

        return new ModLintFixReport(
            AppliedFixes: applied,
            RemainingReport: remaining,
            InitialErrorCount: initial.ErrorCount,
            InitialWarningCount: initial.WarningCount);
    }

    public static string FormatReport(ModLintFixReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        if (report.AppliedFixes.Count == 0)
        {
            sb.AppendLine("No auto-fixes applied.");
        }
        else
        {
            sb.AppendLine($"Applied {report.AppliedFixes.Count} auto-fix(es):");
            foreach (var fix in report.AppliedFixes)
                sb.AppendLine($"  - [{fix.Area}] {fix.File}: {fix.Description}");
        }

        sb.AppendLine(
            $"Delta: errors {report.InitialErrorCount} -> {report.RemainingReport.ErrorCount}, " +
            $"warnings {report.InitialWarningCount} -> {report.RemainingReport.WarningCount}");
        sb.Append(ModLinter.FormatReport(report.RemainingReport));
        return sb.ToString().TrimEnd();
    }

    private static bool IsAreaEnabled(string area, IReadOnlySet<string>? onlyAreas, IReadOnlySet<string>? skipAreas)
    {
        if (onlyAreas is not null && !onlyAreas.Contains(area))
            return false;
        if (skipAreas is not null && skipAreas.Contains(area))
            return false;
        return true;
    }

    private static void EnsureAboutSupports17(string root, List<AppliedLintFix> applied)
    {
        var aboutPath = Path.Combine(root, "About", "About.xml");
        if (!File.Exists(aboutPath))
            return;

        XDocument doc;
        try
        {
            doc = LoadXml(aboutPath);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        var meta = doc.Root;
        if (meta is null)
            return;

        var supportedVersions = meta.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals("supportedVersions", StringComparison.OrdinalIgnoreCase));

        if (supportedVersions is null)
        {
            supportedVersions = new XElement("supportedVersions", new XElement("li", "1.7"));
            var anchor = meta.Element("author") ?? meta.Element("packageId");
            if (anchor is not null)
                anchor.AddAfterSelf(supportedVersions);
            else
                meta.Add(supportedVersions);

            SaveXml(aboutPath, doc);
            applied.Add(new AppliedLintFix(
                "about",
                "missing_supported_version_1_7",
                "About/About.xml",
                "Added <supportedVersions> with <li>1.7</li>."));
            return;
        }

        var has17 = supportedVersions.Elements("li")
            .Select(li => li.Value.Trim())
            .Any(v => v.Equals("1.7", StringComparison.Ordinal) || v.StartsWith("1.7.", StringComparison.Ordinal));

        if (has17)
            return;

        supportedVersions.Add(new XElement("li", "1.7"));
        SaveXml(aboutPath, doc);
        applied.Add(new AppliedLintFix(
            "about",
            "missing_supported_version_1_7",
            "About/About.xml",
            "Added <li>1.7</li> to <supportedVersions>."));
    }

    private static void RemoveShippedPdbFiles(string root, List<AppliedLintFix> applied)
    {
        var assembliesDir = Path.Combine(root, "1.7", "Assemblies");
        if (!Directory.Exists(assembliesDir))
            return;

        var pdbFiles = Directory.GetFiles(assembliesDir, "*.pdb", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        foreach (var pdb in pdbFiles)
        {
            var rel = Path.GetRelativePath(root, pdb).Replace('\\', '/');
            var segments = rel.Split('/');
            if (segments.Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || s.Equals("obj", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            File.Delete(pdb);
            applied.Add(new AppliedLintFix(
                "assemblies",
                "debug_symbol_file",
                rel,
                $"Removed shipped debug symbol file '{rel}'."));
        }
    }

    private static bool ScaffoldMissingKeyedTranslations(string root, List<AppliedLintFix> applied)
    {
        var sourceFiles = RoslynModAnalyzer.EnumerateModSourceFiles(root);
        if (sourceFiles.Count == 0)
            return false;

        var referencedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (fullPath, relPath) in sourceFiles)
        {
            string text;
            try
            {
                text = File.ReadAllText(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(text, ParseOptions, path: relPath);
            var cu = tree.GetCompilationUnitRoot();
            foreach (var inv in cu.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (inv.Expression is not MemberAccessExpressionSyntax access)
                    continue;
                if (!access.Name.Identifier.ValueText.Equals("Translate", StringComparison.Ordinal))
                    continue;

                var receiver = access.Expression;
                while (receiver is ParenthesizedExpressionSyntax paren)
                    receiver = paren.Expression;

                if (receiver is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
                {
                    var key = lit.Token.ValueText;
                    if (IsWellFormedTranslationKey(key))
                        referencedKeys.Add(key);
                }
            }
        }

        if (referencedKeys.Count == 0)
            return false;

        var existingKeys = CollectExistingEnglishKeyedKeys(root);
        var missingKeys = referencedKeys
            .Where(k => !existingKeys.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        if (missingKeys.Count == 0)
            return false;

        var targetPath = Path.Combine(root, "1.7", "Languages", "English", "Keyed", "AutoGenerated.xml");
        const string relTarget = "1.7/Languages/English/Keyed/AutoGenerated.xml";

        XDocument doc;
        XElement rootEl;
        if (File.Exists(targetPath))
        {
            try
            {
                doc = LoadXml(targetPath);
                rootEl = doc.Root ?? new XElement("LanguageData");
                if (doc.Root is null)
                    doc.Add(rootEl);
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        else
        {
            rootEl = new XElement("LanguageData");
            doc = new XDocument(rootEl);
        }

        var presentInTarget = rootEl.Elements()
            .Select(e => e.Name.LocalName)
            .ToHashSet(StringComparer.Ordinal);

        var added = new List<string>();
        foreach (var key in missingKeys)
        {
            if (presentInTarget.Contains(key))
                continue;

            rootEl.Add(new XElement(key, key));
            added.Add(key);
        }

        if (added.Count == 0)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        SaveXml(targetPath, doc);

        var keyPreview = added.Count <= 5
            ? string.Join(", ", added)
            : $"{string.Join(", ", added.Take(5))} (+{added.Count - 5} more)";
        applied.Add(new AppliedLintFix(
            "translations",
            "missing_translation_key",
            relTarget,
            $"Scaffolded {added.Count} missing keyed translation(s): {keyPreview}."));
        return true;
    }

    private static void EnsureLoadFoldersHasV17(string root, bool ensure17Entry, List<AppliedLintFix> applied)
    {
        var loadFoldersPath = Directory.GetFiles(root)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase));
        if (loadFoldersPath is null)
            return;

        XDocument doc;
        try
        {
            doc = LoadXml(loadFoldersPath);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        var rootEl = doc.Root;
        if (rootEl is null)
            return;

        var rel = Path.GetRelativePath(root, loadFoldersPath).Replace('\\', '/');
        var existingV17 = rootEl.Elements()
            .FirstOrDefault(e => e.Name.LocalName.TrimStart('v').Equals("1.7", StringComparison.Ordinal));

        if (existingV17 is null)
        {
            var v17 = new XElement("v1.7");
            var hasRootContent = RootContentFolders.Any(f => Directory.Exists(Path.Combine(root, f)));
            var hasCommon = Directory.Exists(Path.Combine(root, "Common"));
            var has17 = Directory.Exists(Path.Combine(root, "1.7"));

            if (hasRootContent)
                v17.Add(new XElement("li", "/"));
            if (hasCommon)
                v17.Add(new XElement("li", "Common"));
            if (has17)
                v17.Add(new XElement("li", "1.7"));

            if (!v17.HasElements)
                v17.Add(new XElement("li", "/"));

            InsertVersionSectionInOrder(rootEl, v17, new Version(1, 7));
            SaveXml(loadFoldersPath, doc);
            applied.Add(new AppliedLintFix(
                "layout",
                "missing_v1_7_load_folder",
                rel,
                "Added <v1.7> section to LoadFolders.xml."));
            return;
        }

        if (ensure17Entry && Directory.Exists(Path.Combine(root, "1.7")))
        {
            var lists17 = existingV17.Elements("li")
                .Select(li => li.Value.Trim().Replace('\\', '/').Trim('/'))
                .Any(v => v.Equals("1.7", StringComparison.OrdinalIgnoreCase));

            if (!lists17)
            {
                existingV17.Add(new XElement("li", "1.7"));
                SaveXml(loadFoldersPath, doc);
                applied.Add(new AppliedLintFix(
                    "layout",
                    "missing_v1_7_load_folder",
                    rel,
                    "Added <li>1.7</li> to <v1.7> in LoadFolders.xml."));
            }
        }
    }

    private static void InsertVersionSectionInOrder(XElement rootEl, XElement section, Version version)
    {
        foreach (var existing in rootEl.Elements())
        {
            var raw = existing.Name.LocalName.TrimStart('v');
            if (Version.TryParse(raw, out var parsed) && parsed > version)
            {
                existing.AddBeforeSelf(section);
                return;
            }
        }

        rootEl.Add(section);
    }

    private static HashSet<string> CollectExistingEnglishKeyedKeys(string root)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal) { "", "Common", "1.7" };

        try
        {
            foreach (var lf in LoadFolders.Read(root))
            {
                if (lf.Version.Equals("1.7", StringComparison.Ordinal))
                    folders.Add(lf.Path);
            }
        }
        catch (Exception ex) when (ex is SubcoreException or XmlException or IOException)
        {
            // Fall back to default folders when LoadFolders.xml is malformed.
        }

        foreach (var folder in folders)
        {
            var keyedDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Languages", "English", "Keyed")
                : Path.Combine(root, folder, "Languages", "English", "Keyed");
            if (!Directory.Exists(keyedDir))
                continue;

            foreach (var xml in Directory.GetFiles(keyedDir, "*.xml", SearchOption.AllDirectories))
            {
                try
                {
                    var doc = LoadXml(xml);
                    if (doc.Root is null)
                        continue;

                    foreach (var el in doc.Root.Elements())
                        keys.Add(el.Name.LocalName);
                }
                catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
                {
                    // Skip malformed XML files.
                }
            }
        }

        return keys;
    }

    internal static bool IsWellFormedTranslationKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            return false;

        if (!(char.IsLetter(key[0]) || key[0] == '_'))
            return false;

        foreach (var ch in key)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '.' or '-'))
                return false;
        }

        try
        {
            XmlConvert.VerifyNCName(key);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static XDocument LoadXml(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using var reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader);
    }

    private static void SaveXml(string path, XDocument doc)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            OmitXmlDeclaration = false,
        };

        using var ms = new MemoryStream();
        using (var writer = XmlWriter.Create(ms, settings))
        {
            doc.Save(writer);
        }

        var content = Utf8NoBom.GetString(ms.ToArray()).Replace("\r\n", "\n");
        if (!content.EndsWith('\n'))
            content += "\n";

        var tempPath = $"{path}.tmp.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of temp file.
            }

            throw;
        }
    }
}
