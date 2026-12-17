using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Subcore.Core.Lint;

public static class RoslynModAnalyzer
{
    private static readonly CSharpParseOptions ParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    public static void Analyze(string modRoot, List<LintIssue> issues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentNullException.ThrowIfNull(issues);

        var sourceFiles = EnumerateModSourceFiles(modRoot);
        if (sourceFiles.Count == 0)
            return;

        var parsed = new List<ParsedFile>(sourceFiles.Count);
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
            var root = tree.GetCompilationUnitRoot();
            parsed.Add(new ParsedFile(relPath, tree, root));
        }

        if (parsed.Count == 0)
            return;

        var context = RoslynModSyntaxContext.BuildModContext(
            ReadProjectUsings(modRoot) is { } projectUsings ? [.. parsed, projectUsings] : parsed);

        foreach (var file in parsed)
        {
            RoslynPerTickAllocationAnalyzer.AnalyzePerTickAllocations(file, issues);
            RoslynHarmonyAnalyzer.AnalyzeHarmonyInvocations(file, context, issues);
            RoslynHardcodedUiStringAnalyzer.AnalyzeHardcodedUiStrings(file, issues);
        }

        foreach (var classGroup in context.ClassGroups.Values)
        {
            RoslynCSharpRulesAnalyzer.AnalyzeExposableFields(classGroup, context, issues);
            RoslynCSharpRulesAnalyzer.AnalyzeDefOfHygiene(classGroup, context, issues);
            RoslynHarmonyAnalyzer.AnalyzeHarmonyPatchClass(classGroup, context, issues);
        }
    }

    /// <summary>
    /// Turns <c>&lt;Using&gt;</c> items from the mod's project files into the <c>global using</c> directives the
    /// SDK generates for them. The generated file is under obj/, which is never analyzed.
    /// </summary>
    private static ParsedFile? ReadProjectUsings(string modRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var sourceDir = Path.Combine(root, "Source");
        var directives = new SortedSet<string>(StringComparer.Ordinal);
        var projectFiles = Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
            .Where(f => !ShouldExcludeSourceFile(Path.GetRelativePath(sourceDir, f).Replace('\\', '/')))
            .Concat(Directory.EnumerateFiles(root))
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".csproj" or ".props" or ".targets");

        foreach (var projectFile in projectFiles)
        {
            XDocument document;
            try
            {
                document = XDocument.Load(projectFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                continue;
            }

            foreach (var item in document.Descendants().Where(e => e.Name.LocalName == "Using"))
            {
                var alias = ReadItemMetadata(item, "Alias");
                var isStatic = string.Equals(ReadItemMetadata(item, "Static"), "true", StringComparison.OrdinalIgnoreCase);
                foreach (var name in (item.Attribute("Include")?.Value ?? string.Empty)
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (name.Contains('$'))
                        continue;

                    directives.Add(
                        alias is not null ? $"global using {alias} = global::{name};"
                        : isStatic ? $"global using static global::{name};"
                        : $"global using global::{name};");
                }
            }
        }

        if (directives.Count == 0)
            return null;

        var tree = CSharpSyntaxTree.ParseText(string.Join('\n', directives), ParseOptions);
        return new ParsedFile("<project usings>", tree, tree.GetCompilationUnitRoot());
    }

    private static string? ReadItemMetadata(XElement item, string name)
    {
        var value = item.Attribute(name)?.Value
            ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    internal static List<(string FullPath, string RelPath)> EnumerateModSourceFiles(string modRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var sourceDir = Path.Combine(root, "Source");
        if (!Directory.Exists(sourceDir))
            return [];

        var results = new List<(string FullPath, string RelPath)>();
        foreach (var csFile in Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
        {
            var relFromSource = Path.GetRelativePath(sourceDir, csFile).Replace('\\', '/');
            if (ShouldExcludeSourceFile(relFromSource))
                continue;

            var relFromRoot = Path.GetRelativePath(root, csFile).Replace('\\', '/');
            results.Add((csFile, relFromRoot));
        }

        results.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelPath, b.RelPath));
        return results;
    }

    internal static bool ShouldExcludeSourceFile(string relFromSource)
    {
        var segments = relFromSource.Split('/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var segment = segments[i];
            if (segment.StartsWith('.')
                || segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("Tests", StringComparison.OrdinalIgnoreCase)
                || segment.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
