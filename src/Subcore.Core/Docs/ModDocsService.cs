using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Subcore.Core.Mods;

namespace Subcore.Core.Docs;

public static partial class ModDocsService
{
    private const string MetaStartMarker = "<!-- subcore:meta:start -->";
    private const string MetaEndMarker = "<!-- subcore:meta:end -->";
    private static readonly Encoding Utf8NoBom = AtomicFile.Utf8NoBom;

    public static ModDocsResult ProcessMod(string modRoot, ModDocsOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        modRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        options ??= new ModDocsOptions();

        var issues = new List<DocsIssue>();
        var meta = ReadModMetadata(modRoot, issues);
        var slug = !string.IsNullOrWhiteSpace(options.DocsSlugOverride)
            ? options.DocsSlugOverride.Trim()
            : DeriveSlug(modRoot, meta.Name);
        ValidateSlug(slug);

        var siteRoot = !string.IsNullOrWhiteSpace(options.DocsSitePath)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.DocsSitePath))
            : null;
        var syncTargetDir = siteRoot is not null
            ? ResolveSyncTargetDir(siteRoot, slug)
            : null;

        var docsDir = Path.Combine(modRoot, "docs");
        if (!Directory.Exists(docsDir))
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "missing_docs",
                $"Docs directory not found: {docsDir}",
                File: "docs"));

            return new ModDocsResult(
                Ok: false,
                ModRoot: modRoot,
                PackageId: meta.PackageId,
                DocsSlug: slug,
                PagesChecked: 0,
                UpdatedPages: 0,
                Synced: false,
                SyncTargetDir: syncTargetDir,
                SyncedFileCount: 0,
                RemovedStaleFiles: 0,
                Issues: issues);
        }

        var indexMd = Path.Combine(docsDir, "index.md");
        var indexMdx = Path.Combine(docsDir, "index.mdx");
        if (!File.Exists(indexMd) && !File.Exists(indexMdx))
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "missing_index",
                $"Missing required docs/index.md in {docsDir}.",
                File: "docs/index.md"));
        }

        var markdownFiles = Directory.GetFiles(docsDir, "*.*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".md" or ".mdx")
            .Order(StringComparer.Ordinal)
            .ToList();

        var updatedPages = 0;
        foreach (var file in markdownFiles)
        {
            if (ProcessMarkdownFile(docsDir, file, meta, options.CheckOnly, issues))
                updatedPages++;
        }

        if (siteRoot is not null)
            CheckStarlightSite(siteRoot, slug, issues);

        var synced = false;
        var syncedFileCount = 0;
        var removedStaleFiles = 0;

        if (syncTargetDir is not null)
        {
            if (options.CheckOnly)
            {
                CheckSyncState(docsDir, syncTargetDir, issues);
            }
            else if (!issues.Any(i => i.Severity == DocsIssueSeverity.Error))
            {
                (syncedFileCount, removedStaleFiles) = SyncDocsDirectory(docsDir, syncTargetDir, slug);
                synced = true;
            }
        }

        var ok = !issues.Any(i => i.Severity == DocsIssueSeverity.Error);
        return new ModDocsResult(
            Ok: ok,
            ModRoot: modRoot,
            PackageId: meta.PackageId,
            DocsSlug: slug,
            PagesChecked: markdownFiles.Count,
            UpdatedPages: updatedPages,
            Synced: synced,
            SyncTargetDir: syncTargetDir,
            SyncedFileCount: syncedFileCount,
            RemovedStaleFiles: removedStaleFiles,
            Issues: issues);
    }

    public static AllModDocsResult ProcessAll(
        string projectsDir,
        IReadOnlyList<string>? ignoreProjects = null,
        ModDocsOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectsDir);
        if (!Directory.Exists(projectsDir))
            return new AllModDocsResult(Ok: false, ModsProcessed: 0, ModsFailed: 0, Mods: []);

        var ignoreSet = new HashSet<string>(ignoreProjects ?? [], StringComparer.OrdinalIgnoreCase);
        var modFolders = Directory.GetDirectories(projectsDir)
            .Where(ModRepo.IsRepo)
            .Where(d => !ignoreSet.Contains(Path.GetFileName(d)))
            .Where(d => Directory.Exists(Path.Combine(d, "docs")))
            .Order(StringComparer.Ordinal)
            .ToList();

        var results = new List<ModDocsResult>(modFolders.Count);
        foreach (var folder in modFolders)
            results.Add(ProcessMod(folder, options));

        var failed = results.Count(r => !r.Ok);
        return new AllModDocsResult(
            Ok: failed == 0,
            ModsProcessed: results.Count,
            ModsFailed: failed,
            Mods: results);
    }

    public static string DeriveSlug(string modRoot, string modName)
    {
        if (!string.IsNullOrWhiteSpace(modRoot))
        {
            var configPath = Path.Combine(modRoot, ModConfig.FileName);
            if (File.Exists(configPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(
                        File.ReadAllText(configPath),
                        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var propName in new[] { "docsSlug", "docs_slug" })
                        {
                            if (doc.RootElement.TryGetProperty(propName, out var prop)
                                && prop.ValueKind == JsonValueKind.String
                                && prop.GetString()?.Trim() is { Length: > 0 } configured)
                            {
                                return configured;
                            }
                        }
                    }
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return ToKebabCase(modName);
    }

    public static string FormatReport(ModDocsResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        var status = result.Ok ? "OK" : "FAILED";
        sb.AppendLine($"[{status}] {result.PackageId} (slug: {result.DocsSlug}) — {result.PagesChecked} page(s) checked, {result.UpdatedPages} updated");

        if (result.SyncTargetDir is not null)
        {
            sb.AppendLine(result.Synced
                ? $"  Synced {result.SyncedFileCount} file(s) -> {result.SyncTargetDir} ({result.RemovedStaleFiles} stale removed)"
                : $"  Sync target: {result.SyncTargetDir}");
        }

        foreach (var issue in result.Issues)
        {
            var location = issue.File is not null
                ? issue.Line is not null ? $" ({issue.File}:{issue.Line})" : $" ({issue.File})"
                : "";
            sb.AppendLine($"  [{issue.Severity}] {issue.Code}{location}: {issue.Message}");
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatAllReport(AllModDocsResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        sb.AppendLine($"Processed {result.ModsProcessed} mod(s), {result.ModsFailed} failed.");
        foreach (var mod in result.Mods)
        {
            sb.AppendLine();
            sb.AppendLine(FormatReport(mod));
        }

        return sb.ToString().TrimEnd();
    }

    private static ModMetadata ReadModMetadata(string modRoot, List<DocsIssue> issues)
    {
        var fallbackName = Path.GetFileName(modRoot);
        var aboutPath = Path.Combine(modRoot, "About", "About.xml");
        if (!File.Exists(aboutPath))
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Warning,
                "missing_about",
                $"About/About.xml not found in {modRoot}.",
                File: "About/About.xml"));
            return new ModMetadata(fallbackName, fallbackName, null, []);
        }

        try
        {
            var about = ModRepo.ReadXml(aboutPath);
            var packageId = ElementText(about, "packageId") ?? fallbackName;
            var name = ElementText(about, "name") ?? packageId;
            var version = ElementText(about, "modVersion");
            var supportedVersions = about.Element("supportedVersions")?
                .Elements("li")
                .Select(x => x.Value.Trim())
                .Where(x => x.Length > 0)
                .ToList() ?? [];

            return new ModMetadata(packageId, name, version, supportedVersions);
        }
        catch (SubcoreException e)
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "invalid_about",
                e.Message,
                File: "About/About.xml"));
            return new ModMetadata(fallbackName, fallbackName, null, []);
        }
    }

    private static bool ProcessMarkdownFile(
        string docsDir,
        string filePath,
        ModMetadata meta,
        bool checkOnly,
        List<DocsIssue> issues)
    {
        var relPath = NormalizeRelativePath(Path.GetRelativePath(docsDir, filePath));
        var raw = File.ReadAllText(filePath);
        var newline = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var endsWithNewline = raw.EndsWith('\n');
        var lines = SplitLines(raw);

        var bodyStartIndex = ValidateFrontmatter(lines, relPath, issues);
        var modified = ProcessMetadataMarkers(lines, bodyStartIndex, meta, relPath, checkOnly, issues);

        if (modified && !checkOnly)
        {
            var updated = string.Join(newline, lines);
            if (endsWithNewline)
                updated += newline;
            File.WriteAllText(filePath, updated, Utf8NoBom);
        }

        ValidateBody(docsDir, filePath, relPath, lines, bodyStartIndex, issues);
        return modified && !checkOnly;
    }

    private static int ValidateFrontmatter(List<string> lines, string relPath, List<DocsIssue> issues)
    {
        if (lines.Count == 0 || lines[0].TrimEnd() != "---")
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "missing_frontmatter",
                "Markdown file must start with YAML frontmatter ('---').",
                File: relPath,
                Line: 1));
            return 0;
        }

        var closingIndex = -1;
        for (var i = 1; i < lines.Count; i++)
        {
            if (lines[i].TrimEnd() == "---")
            {
                closingIndex = i;
                break;
            }
        }

        if (closingIndex < 0)
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "unclosed_frontmatter",
                "YAML frontmatter is missing a closing '---' delimiter.",
                File: relPath,
                Line: 1));
            return 0;
        }

        var hasTitle = false;
        var hasDescription = false;

        for (var i = 1; i < closingIndex; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                continue;

            if (char.IsWhiteSpace(line[0]))
                continue;

            var match = FrontmatterKeyRegex().Match(line);
            if (!match.Success)
                continue;

            var key = match.Groups[1].Value;
            var value = match.Groups[2].Value.Trim();

            var isNonEmpty = IsYamlValueNonEmpty(value, lines, i + 1, closingIndex);
            if (key == "title" && isNonEmpty)
                hasTitle = true;
            else if (key == "description" && isNonEmpty)
                hasDescription = true;
        }

        if (!hasTitle)
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "missing_title",
                "YAML frontmatter must contain a non-empty 'title'.",
                File: relPath,
                Line: 1));
        }

        if (!hasDescription)
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "missing_description",
                "YAML frontmatter must contain a non-empty 'description'.",
                File: relPath,
                Line: 1));
        }

        return closingIndex + 1;
    }

    private static bool IsYamlValueNonEmpty(string inlineValue, List<string> lines, int nextLineIndex, int closingIndex)
    {
        if (inlineValue is "|" or ">" or "|-" or ">-" or "|+" or ">+")
        {
            for (var i = nextLineIndex; i < closingIndex; i++)
            {
                var line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                return char.IsWhiteSpace(line[0]);
            }

            return false;
        }

        if (inlineValue.Length >= 2 &&
            ((inlineValue[0] == '"' && inlineValue[^1] == '"') || (inlineValue[0] == '\'' && inlineValue[^1] == '\'')))
        {
            inlineValue = inlineValue[1..^1];
        }

        return !string.IsNullOrWhiteSpace(inlineValue);
    }

    private static bool ProcessMetadataMarkers(
        List<string> lines,
        int startIndex,
        ModMetadata meta,
        string relPath,
        bool checkOnly,
        List<DocsIssue> issues)
    {
        var expectedLines = BuildMetadataLines(meta);
        var modified = false;

        for (var i = startIndex; i < lines.Count; i++)
        {
            if (lines[i].Trim() != MetaStartMarker)
                continue;

            var endIndex = -1;
            for (var j = i + 1; j < lines.Count; j++)
            {
                if (lines[j].Trim() == MetaEndMarker)
                {
                    endIndex = j;
                    break;
                }
            }

            if (endIndex < 0)
            {
                issues.Add(new DocsIssue(
                    DocsIssueSeverity.Error,
                    "unclosed_meta_marker",
                    $"Found '{MetaStartMarker}' without matching '{MetaEndMarker}'.",
                    File: relPath,
                    Line: i + 1));
                break;
            }

            var existingCount = endIndex - (i + 1);
            var differs = existingCount != expectedLines.Count;
            if (!differs)
            {
                for (var k = 0; k < expectedLines.Count; k++)
                {
                    if (!string.Equals(lines[i + 1 + k], expectedLines[k], StringComparison.Ordinal))
                    {
                        differs = true;
                        break;
                    }
                }
            }

            if (differs)
            {
                if (checkOnly)
                {
                    issues.Add(new DocsIssue(
                        DocsIssueSeverity.Error,
                        "stale_metadata",
                        "Metadata block is out of date with About/About.xml.",
                        File: relPath,
                        Line: i + 1));
                }
                else
                {
                    lines.RemoveRange(i + 1, existingCount);
                    lines.InsertRange(i + 1, expectedLines);
                    endIndex = i + 1 + expectedLines.Count;
                    modified = true;
                }
            }

            i = endIndex;
        }

        return modified;
    }

    private static List<string> BuildMetadataLines(ModMetadata meta) =>
    [
        $"- **Mod:** {meta.Name}",
        $"- **Package ID:** `{meta.PackageId}`",
        $"- **Version:** {meta.Version ?? "N/A"}",
        $"- **Supported Versions:** {(meta.SupportedVersions.Count > 0 ? string.Join(", ", meta.SupportedVersions) : "N/A")}",
    ];

    private static void ValidateBody(
        string docsDir,
        string filePath,
        string relPath,
        List<string> lines,
        int bodyStartIndex,
        List<DocsIssue> issues)
    {
        var fileDir = Path.GetDirectoryName(filePath)!;
        char? fenceChar = null;
        var fenceLen = 0;

        for (var i = bodyStartIndex; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmedStart = TrimUpToThreeLeadingSpaces(line);

            if (TryMatchFence(trimmedStart, out var ch, out var len))
            {
                if (fenceChar is null)
                {
                    fenceChar = ch;
                    fenceLen = len;
                }
                else if (ch == fenceChar && len >= fenceLen && trimmedStart[len..].Trim().Length == 0)
                {
                    fenceChar = null;
                    fenceLen = 0;
                }

                continue;
            }

            if (fenceChar is not null)
                continue;

            if (trimmedStart.Length > 0 && trimmedStart[0] == '#' &&
                (trimmedStart.Length == 1 || trimmedStart[1] is ' ' or '\t'))
            {
                issues.Add(new DocsIssue(
                    DocsIssueSeverity.Error,
                    "duplicate_h1",
                    "Duplicate top-level '# ' H1 heading; Starlight renders frontmatter 'title' as the page H1.",
                    File: relPath,
                    Line: i + 1));
            }

            ValidateLinksInLine(docsDir, fileDir, relPath, line, i + 1, issues);
        }
    }

    private static void ValidateLinksInLine(
        string docsDir,
        string fileDir,
        string relPath,
        string line,
        int lineNumber,
        List<DocsIssue> issues)
    {
        var i = 0;
        while (i < line.Length)
        {
            if (line[i] == '`')
            {
                var tickCount = 0;
                while (i + tickCount < line.Length && line[i + tickCount] == '`')
                    tickCount++;

                var closeIdx = FindClosingBackticks(line, i + tickCount, tickCount);
                i = closeIdx >= 0 ? closeIdx + tickCount : i + tickCount;
                continue;
            }

            if (line[i] == '\\' && i + 1 < line.Length)
            {
                i += 2;
                continue;
            }

            if (line[i] != '[')
            {
                i++;
                continue;
            }

            var isImage = i > 0 && line[i - 1] == '!' && !IsEscaped(line, i - 1);
            var closeBracket = FindMatchingBracket(line, i + 1);
            if (closeBracket < 0)
            {
                i++;
                continue;
            }

            if (closeBracket + 1 >= line.Length || line[closeBracket + 1] != '(')
            {
                i = closeBracket + 1;
                continue;
            }

            if (!TryReadLinkTarget(line, closeBracket + 2, out var rawTarget, out var afterParen))
            {
                i = closeBracket + 2;
                continue;
            }

            ValidateTarget(docsDir, fileDir, relPath, rawTarget, isImage, lineNumber, issues);
            i = afterParen;
        }
    }

    private static void ValidateTarget(
        string docsDir,
        string fileDir,
        string relPath,
        string rawTarget,
        bool isImage,
        int lineNumber,
        List<DocsIssue> issues)
    {
        var target = rawTarget.Trim();
        if (target.Length == 0 || target.StartsWith('#'))
            return;

        if (UriSchemeRegex().IsMatch(target))
            return;

        var queryIdx = target.IndexOfAny(['?', '#']);
        if (queryIdx >= 0)
            target = target[..queryIdx];

        if (string.IsNullOrWhiteSpace(target))
            return;

        try
        {
            target = Uri.UnescapeDataString(target);
        }
        catch (UriFormatException)
        {
            // Keep raw target if percent-encoding is malformed; existence check will catch it if invalid.
        }

        var resolved = Path.GetFullPath(Path.Combine(fileDir, target));
        if (!IsInsideDirectory(resolved, docsDir))
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                isImage ? "broken_asset" : "broken_link",
                $"Target '{rawTarget}' resolves outside docs/.",
                File: relPath,
                Line: lineNumber));
            return;
        }

        if (isImage)
        {
            if (!File.Exists(resolved))
            {
                issues.Add(new DocsIssue(
                    DocsIssueSeverity.Error,
                    "broken_asset",
                    $"Referenced asset '{rawTarget}' does not exist.",
                    File: relPath,
                    Line: lineNumber));
            }

            return;
        }

        if (!LinkTargetExists(resolved, docsDir))
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "broken_link",
                $"Referenced link '{rawTarget}' does not exist.",
                File: relPath,
                Line: lineNumber));
        }
    }

    private static bool LinkTargetExists(string resolved, string docsDir)
    {
        if (File.Exists(resolved))
            return true;

        var trimmed = resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!IsInsideDirectory(trimmed, docsDir))
            return false;

        if (string.IsNullOrEmpty(Path.GetExtension(trimmed)) &&
            (File.Exists(trimmed + ".md") || File.Exists(trimmed + ".mdx")))
        {
            return true;
        }

        return Directory.Exists(trimmed) &&
            (File.Exists(Path.Combine(trimmed, "index.md")) || File.Exists(Path.Combine(trimmed, "index.mdx")));
    }

    private static void CheckStarlightSite(string siteRoot, string slug, List<DocsIssue> issues)
    {
        if (!Directory.Exists(siteRoot))
            return;

        var astroConfigs = Directory.GetFiles(siteRoot, "astro.config.*");
        if (astroConfigs.Length == 0)
            return;

        var mentioned = astroConfigs.Any(cfg =>
            File.ReadAllText(cfg).Contains(slug, StringComparison.OrdinalIgnoreCase));

        if (!mentioned)
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Warning,
                "unregistered_slug",
                $"Starlight config does not mention slug '{slug}'.",
                File: Path.GetFileName(astroConfigs[0])));
        }
    }

    private static void CheckSyncState(string docsDir, string targetDir, List<DocsIssue> issues)
    {
        if (!Directory.Exists(targetDir))
        {
            issues.Add(new DocsIssue(
                DocsIssueSeverity.Error,
                "sync_out_of_date",
                $"Sync target directory does not exist: {targetDir}",
                File: targetDir));
            return;
        }

        var sourceFiles = EnumerateRelativeFiles(docsDir);
        var targetFiles = EnumerateRelativeFiles(targetDir);
        var sourceSet = new HashSet<string>(sourceFiles, StringComparer.Ordinal);

        foreach (var rel in sourceFiles)
        {
            var src = Path.Combine(docsDir, rel);
            var dst = Path.Combine(targetDir, rel);
            if (!File.Exists(dst))
            {
                issues.Add(new DocsIssue(
                    DocsIssueSeverity.Error,
                    "sync_out_of_date",
                    $"Missing synced file: {NormalizeRelativePath(rel)}",
                    File: NormalizeRelativePath(rel)));
            }
            else if (!FilesEqual(src, dst))
            {
                issues.Add(new DocsIssue(
                    DocsIssueSeverity.Error,
                    "sync_out_of_date",
                    $"Synced file is out of date: {NormalizeRelativePath(rel)}",
                    File: NormalizeRelativePath(rel)));
            }
        }

        foreach (var rel in targetFiles)
        {
            if (!sourceSet.Contains(rel))
            {
                issues.Add(new DocsIssue(
                    DocsIssueSeverity.Error,
                    "sync_out_of_date",
                    $"Stale file in sync target: {NormalizeRelativePath(rel)}",
                    File: NormalizeRelativePath(rel)));
            }
        }
    }

    private static void ValidateSlug(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)
            || slug is "." or ".."
            || slug.Contains('/')
            || slug.Contains('\\')
            || slug.Contains(':')
            || slug.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new SubcoreException($"Invalid docs slug '{slug}'. Expected a single path segment without separators or traversal.");
        }
    }

    private static string ResolveSyncTargetDir(string siteRoot, string slug)
    {
        var docsContentRoot = Path.Combine(siteRoot, "src", "content", "docs");
        var targetDir = Path.GetFullPath(Path.Combine(docsContentRoot, slug));
        if (!PathHelpers.IsPathWithinRoot(docsContentRoot, targetDir, allowEqual: false))
            throw new SubcoreException($"Invalid docs slug '{slug}': target escapes '{docsContentRoot}'.");

        return targetDir;
    }

    private static (int SyncedCount, int RemovedStaleCount) SyncDocsDirectory(
        string docsDir,
        string targetDir,
        string slug)
    {
        var sourceFiles = EnumerateRelativeFiles(docsDir);
        var sourceSet = new HashSet<string>(sourceFiles, StringComparer.Ordinal);
        var removedStale = Directory.Exists(targetDir)
            ? EnumerateRelativeFiles(targetDir).Count(f => !sourceSet.Contains(f))
            : 0;

        var parentDir = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parentDir);

        var stagingDir = Path.Combine(parentDir, $".{slug}.staging.{Guid.NewGuid():N}");
        var backupDir = Path.Combine(parentDir, $".{slug}.backup.{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(stagingDir);
            foreach (var rel in sourceFiles)
            {
                var src = Path.Combine(docsDir, rel);
                var dst = Path.Combine(stagingDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, overwrite: true);
            }

            if (Directory.Exists(targetDir))
            {
                Directory.Move(targetDir, backupDir);
                try
                {
                    Directory.Move(stagingDir, targetDir);
                }
                catch
                {
                    if (!Directory.Exists(targetDir) && Directory.Exists(backupDir))
                        Directory.Move(backupDir, targetDir);
                    throw;
                }

                if (Directory.Exists(backupDir))
                    Directory.Delete(backupDir, recursive: true);
            }
            else
            {
                Directory.Move(stagingDir, targetDir);
            }

            return (sourceFiles.Count, removedStale);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    private static List<string> EnumerateRelativeFiles(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static bool FilesEqual(string a, string b)
    {
        var infoA = new FileInfo(a);
        var infoB = new FileInfo(b);
        if (infoA.Length != infoB.Length)
            return false;

        return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }

    private static bool IsInsideDirectory(string candidatePath, string rootDir)
    {
        var fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return fullCandidate.Equals(fullRoot, comparison) ||
            fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }

    private static string ToKebabCase(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "mod";

        var sb = new StringBuilder(input.Length + 8);
        var prevDash = true;

        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (char.IsAsciiLetterOrDigit(c))
            {
                if (char.IsAsciiLetterUpper(c) && !prevDash && i > 0)
                {
                    var prev = input[i - 1];
                    var nextIsLower = i + 1 < input.Length && char.IsAsciiLetterLower(input[i + 1]);
                    if (char.IsAsciiLetterLower(prev) || char.IsAsciiDigit(prev) || (char.IsAsciiLetterUpper(prev) && nextIsLower))
                        sb.Append('-');
                }

                sb.Append(char.ToLowerInvariant(c));
                prevDash = false;
            }
            else if (!prevDash)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        var result = sb.ToString().Trim('-');
        return result.Length > 0 ? result : "mod";
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/');

    private static string? ElementText(XElement parent, string name) =>
        parent.Element(name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                var end = i > start && text[i - 1] == '\r' ? i - 1 : i;
                lines.Add(text[start..end]);
                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            var end = text.EndsWith('\r') ? text.Length - 1 : text.Length;
            lines.Add(text[start..end]);
        }

        return lines;
    }

    private static string TrimUpToThreeLeadingSpaces(string line)
    {
        var spaces = 0;
        while (spaces < 3 && spaces < line.Length && line[spaces] == ' ')
            spaces++;
        return line[spaces..];
    }

    private static bool TryMatchFence(string trimmedStart, out char fenceChar, out int fenceLen)
    {
        fenceChar = default;
        fenceLen = 0;
        if (trimmedStart.Length < 3 || trimmedStart[0] is not ('`' or '~'))
            return false;

        var ch = trimmedStart[0];
        var len = 0;
        while (len < trimmedStart.Length && trimmedStart[len] == ch)
            len++;

        if (len < 3)
            return false;

        if (ch == '`' && trimmedStart[len..].Contains('`'))
            return false;

        fenceChar = ch;
        fenceLen = len;
        return true;
    }

    private static int FindClosingBackticks(string line, int start, int tickCount)
    {
        for (var i = start; i < line.Length; i++)
        {
            if (line[i] != '`')
                continue;

            var count = 0;
            while (i + count < line.Length && line[i + count] == '`')
                count++;

            if (count == tickCount)
                return i;

            i += count - 1;
        }

        return -1;
    }

    private static bool IsEscaped(string line, int index)
    {
        var backslashes = 0;
        for (var i = index - 1; i >= 0 && line[i] == '\\'; i--)
            backslashes++;
        return backslashes % 2 == 1;
    }

    private static int FindMatchingBracket(string line, int start)
    {
        var depth = 1;
        for (var i = start; i < line.Length; i++)
        {
            if (line[i] == '\\')
            {
                i++;
                continue;
            }

            if (line[i] == '[')
                depth++;
            else if (line[i] == ']' && --depth == 0)
                return i;
        }

        return -1;
    }

    private static bool TryReadLinkTarget(string line, int start, out string target, out int afterParen)
    {
        target = "";
        afterParen = start;

        var i = start;
        while (i < line.Length && char.IsWhiteSpace(line[i]))
            i++;

        if (i >= line.Length)
            return false;

        if (line[i] == '<')
        {
            var endAngle = line.IndexOf('>', i + 1);
            if (endAngle < 0)
                return false;

            target = line[(i + 1)..endAngle];
            var closeParen = line.IndexOf(')', endAngle + 1);
            if (closeParen < 0)
                return false;

            afterParen = closeParen + 1;
            return true;
        }

        var depth = 1;
        var targetEnd = -1;
        for (var j = i; j < line.Length; j++)
        {
            var c = line[j];
            if (c == '\\')
            {
                j++;
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                if (--depth == 0)
                {
                    if (targetEnd < 0)
                        targetEnd = j;
                    target = line[i..targetEnd];
                    afterParen = j + 1;
                    return true;
                }
            }
            else if (char.IsWhiteSpace(c) && targetEnd < 0)
            {
                targetEnd = j;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^([A-Za-z0-9_-]+)\s*:\s*(.*)$")]
    private static partial Regex FrontmatterKeyRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex UriSchemeRegex();

    private sealed record ModMetadata(
        string PackageId,
        string Name,
        string? Version,
        IReadOnlyList<string> SupportedVersions);
}
