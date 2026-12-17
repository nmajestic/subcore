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

        var context = RoslynModSyntaxContext.BuildModContext(parsed);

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
