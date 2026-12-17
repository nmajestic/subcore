using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Subcore.Core.Lint;

internal static partial class ModAboutLinter
{
    private static readonly string[] PlaceholderTokens = ["TODO", "YourName", "your.mod.id", "REPLACE_ME"];

    internal static string CheckAbout(string root, ModLintOptions options, List<LintIssue> issues)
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
                ModLinter.LineOf(meta),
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
                ModLinter.LineOf(meta.Element("packageId")),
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
                ModLinter.LineOf(meta.Element("packageId")),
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
                ModLinter.LineOf(meta.Element("supportedVersions") ?? meta),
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
                    ModLinter.LineOf(el ?? meta),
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
                    ModLinter.LineOf(el),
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
                        ModLinter.LineOf(li),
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
                        ModLinter.LineOf(li),
                        $"Install '{depId}' or verify its packageId."));
                }
            }
        }

        return packageId;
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

                var doc = ModLinter.TryLoadXml(about);
                var pkg = doc?.Root?.Element("packageId")?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(pkg))
                    result.Add(pkg);
            }
        }

        return result;
    }

    private static bool ContainsPlaceholder(string value) =>
        PlaceholderTokens.Any(token => value.Contains(token, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^[a-zA-Z0-9]+(\.[a-zA-Z0-9]+)+$")]
    private static partial Regex PackageIdRegex();
}
