using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Core.Publish;

public static class PublishPrepService
{
    public const long MaxWorkshopPreviewBytes = 1024 * 1024;

    private static readonly DateTimeOffset DeterministicTimestamp = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47];

    private static readonly string[] ExcludedFileNames =
    [
        ".subcore-deploy.json",
        "subcore.json",
    ];

    private static readonly string[] ExcludedSegments =
    [
        "Scenarios",
        "docs",
        "Source",
        "Tests",
        ".git",
    ];

    public static PublishPrepResult Prepare(PublishPrepRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var modRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.ModRoot));
        var errors = new List<string>();
        var warnings = new List<string>();
        var updatedFiles = new List<string>();

        ModRepo mod;
        try
        {
            mod = ModRepo.Open(modRoot);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
        {
            errors.Add(ex.Message);
            return Failed(modRoot, string.Empty, null, null, false, null, updatedFiles, errors, warnings);
        }

        if (request.LintGate is not null)
        {
            var (lintOk, lintErrors, lintWarnings) = request.LintGate(mod.Root);
            warnings.AddRange(lintWarnings);
            if (!lintOk || lintErrors.Count > 0)
            {
                if (lintErrors.Count > 0)
                    errors.AddRange(lintErrors);
                else
                    errors.Add("Lint gate failed.");

                return Failed(mod.Root, mod.PackageId, mod.Version, null, false, null, updatedFiles, errors, warnings);
            }
        }

        var aboutPath = Path.Combine(mod.Root, "About", "About.xml");
        XDocument aboutDoc;
        try
        {
            aboutDoc = XDocument.Load(aboutPath, LoadOptions.PreserveWhitespace);
        }
        catch (Exception ex)
        {
            errors.Add($"Could not parse {aboutPath}: {ex.Message}");
            return Failed(mod.Root, mod.PackageId, mod.Version, null, false, null, updatedFiles, errors, warnings);
        }

        var aboutRoot = aboutDoc.Root;
        if (aboutRoot is null)
        {
            errors.Add($"{aboutPath} has no root XML element.");
            return Failed(mod.Root, mod.PackageId, mod.Version, null, false, null, updatedFiles, errors, warnings);
        }

        RequireNonEmptyElement(aboutRoot, "name", errors);
        RequireNonEmptyElement(aboutRoot, "author", errors);
        RequireNonEmptyElement(aboutRoot, "description", errors);

        var hasRimWorld17 = aboutRoot
            .Element("supportedVersions")?
            .Elements("li")
            .Any(e => string.Equals(e.Value.Trim(), "1.7", StringComparison.Ordinal)) == true;
        if (!hasRimWorld17)
            errors.Add("About/About.xml <supportedVersions> must include 1.7.");

        var (preservedPublishedFileId, publishedFileId) = ReadPublishedFileId(mod.Root, warnings);

        if (request.RequirePreview)
            ValidatePreviewPng(mod.Root, errors);

        var oldVersion = aboutRoot.Element("modVersion")?.Value.Trim() is { Length: > 0 } current
            ? current
            : "0.1.0";

        string? newVersion = oldVersion;
        try
        {
            if (request.ExplicitVersion is not null)
            {
                var (major, minor, patch) = ParseSemVer(request.ExplicitVersion, allowPrerelease: false);
                newVersion = $"{major}.{minor}.{patch}";
            }
            else if (request.Bump != VersionBumpKind.None)
            {
                newVersion = BumpSemVer(oldVersion, request.Bump);
            }
        }
        catch (SubcoreException ex)
        {
            errors.Add(ex.Message);
            newVersion = null;
        }

        if (errors.Count > 0 || newVersion is null)
        {
            return Failed(
                mod.Root,
                mod.PackageId,
                oldVersion,
                newVersion,
                preservedPublishedFileId,
                publishedFileId,
                updatedFiles,
                errors,
                warnings);
        }

        var versionChanged = request.ExplicitVersion is not null || request.Bump != VersionBumpKind.None;
        if (versionChanged && !request.DryRun)
        {
            UpdateAboutVersion(aboutDoc, aboutRoot, aboutPath, newVersion);
            updatedFiles.Add("About/About.xml");

            var propsPath = Path.Combine(mod.Root, "Directory.Build.props");
            if (File.Exists(propsPath))
            {
                UpdateDirectoryBuildProps(propsPath, newVersion);
                updatedFiles.Add("Directory.Build.props");
            }

            var changelogPath = Path.Combine(mod.Root, "CHANGELOG.md");
            if (request.ChangelogNote is not null || File.Exists(changelogPath))
            {
                UpdateChangelog(changelogPath, newVersion, request.ChangelogNote);
                updatedFiles.Add("CHANGELOG.md");
            }

            mod = ModRepo.Open(mod.Root);
        }

        var plannedReleaseFolder = Path.GetFullPath(
            request.OutputDir ?? Path.Combine(mod.Root, "artifacts", "workshop", mod.FolderName));

        if (request.DryRun)
        {
            var dryRunChecklist = BuildChecklist(
                plannedReleaseFolder,
                newVersion,
                preservedPublishedFileId,
                publishedFileId);

            return new PublishPrepResult(
                Ok: true,
                ModRoot: mod.Root,
                PackageId: mod.PackageId,
                OldVersion: oldVersion,
                NewVersion: newVersion,
                PreservedPublishedFileId: preservedPublishedFileId,
                PublishedFileId: publishedFileId,
                ReleaseFolder: null,
                ZipPath: null,
                FileCount: 0,
                UpdatedFiles: updatedFiles,
                Errors: errors,
                Warnings: warnings,
                Checklist: dryRunChecklist);
        }

        if (!request.SkipBuild && mod.BuildTargets().Count > 0)
        {
            var tasks = new ModTasks(mod, new ToolRunner(capture: true));
            foreach (var step in tasks.BuildAndTest())
            {
                if (step.Failed)
                {
                    errors.Add(string.IsNullOrWhiteSpace(step.Output)
                        ? $"Step '{step.Name}' failed."
                        : $"Step '{step.Name}' failed:\n{step.Output}");

                    return Failed(
                        mod.Root,
                        mod.PackageId,
                        oldVersion,
                        newVersion,
                        preservedPublishedFileId,
                        publishedFileId,
                        updatedFiles,
                        errors,
                        warnings);
                }
            }
        }

        var releaseFiles = CollectReleaseFiles(mod);
        WriteReleaseFolder(mod.Root, plannedReleaseFolder, releaseFiles);

        var zipParent = Path.GetDirectoryName(plannedReleaseFolder) ?? mod.Root;
        var zipPath = Path.Combine(zipParent, $"{mod.FolderName}-{newVersion}.zip");
        WriteDeterministicZip(zipPath, mod.FolderName, releaseFiles);

        var checklist = BuildChecklist(
            plannedReleaseFolder,
            newVersion,
            preservedPublishedFileId,
            publishedFileId);

        return new PublishPrepResult(
            Ok: true,
            ModRoot: mod.Root,
            PackageId: mod.PackageId,
            OldVersion: oldVersion,
            NewVersion: newVersion,
            PreservedPublishedFileId: preservedPublishedFileId,
            PublishedFileId: publishedFileId,
            ReleaseFolder: plannedReleaseFolder,
            ZipPath: zipPath,
            FileCount: releaseFiles.Count,
            UpdatedFiles: updatedFiles,
            Errors: errors,
            Warnings: warnings,
            Checklist: checklist);
    }

    public static string BumpSemVer(string currentVersion, VersionBumpKind bump)
    {
        var (major, minor, patch) = ParseSemVer(currentVersion, allowPrerelease: true);
        return bump switch
        {
            VersionBumpKind.None => $"{major}.{minor}.{patch}",
            VersionBumpKind.Patch => $"{major}.{minor}.{patch + 1}",
            VersionBumpKind.Minor => $"{major}.{minor + 1}.0",
            VersionBumpKind.Major => $"{major + 1}.0.0",
            _ => throw new ArgumentOutOfRangeException(nameof(bump), bump, null),
        };
    }

    public static string FormatReport(PublishPrepResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        sb.AppendLine($"Publish Prep: {(result.Ok ? "READY" : "FAILED")}");
        if (!string.IsNullOrEmpty(result.PackageId))
            sb.AppendLine($"PackageId: {result.PackageId}");
        if (result.OldVersion is not null || result.NewVersion is not null)
            sb.AppendLine($"Version: {result.OldVersion ?? "?"} -> {result.NewVersion ?? "?"}");
        sb.AppendLine(result.PreservedPublishedFileId
            ? $"PublishedFileId: {result.PublishedFileId} (preserved)"
            : "PublishedFileId: none");

        if (result.ReleaseFolder is not null)
            sb.AppendLine($"Release Folder: {result.ReleaseFolder} ({result.FileCount} files)");
        if (result.ZipPath is not null)
            sb.AppendLine($"Release Zip: {result.ZipPath}");

        if (result.UpdatedFiles.Count > 0)
        {
            sb.AppendLine("Updated Files:");
            foreach (var file in result.UpdatedFiles)
                sb.AppendLine($"  - {file}");
        }

        if (result.Warnings.Count > 0)
        {
            sb.AppendLine("Warnings:");
            foreach (var warning in result.Warnings)
                sb.AppendLine($"  - {warning}");
        }

        if (result.Errors.Count > 0)
        {
            sb.AppendLine("Errors:");
            foreach (var error in result.Errors)
                sb.AppendLine($"  - {error}");
        }

        if (result.Checklist.Count > 0)
        {
            sb.AppendLine("Manual Upload Checklist:");
            for (var i = 0; i < result.Checklist.Count; i++)
                sb.AppendLine($"  {i + 1}. {result.Checklist[i]}");
        }

        return sb.ToString().TrimEnd();
    }

    private static (int Major, int Minor, int Patch) ParseSemVer(string version, bool allowPrerelease)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new SubcoreException("Version cannot be empty. Expected Major.Minor.Patch.");

        var trimmed = version.Trim();
        var dashIndex = trimmed.IndexOf('-');
        if (dashIndex >= 0)
        {
            if (!allowPrerelease)
                throw new SubcoreException($"Invalid version '{version}'. Expected Major.Minor.Patch without prerelease suffix.");
            trimmed = trimmed[..dashIndex];
        }

        var parts = trimmed.Split('.');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            throw new SubcoreException($"Invalid semantic version '{version}'. Expected Major.Minor.Patch.");
        }

        return (major, minor, patch);
    }

    private static void RequireNonEmptyElement(XElement aboutRoot, string elementName, List<string> errors)
    {
        var value = aboutRoot.Element(elementName)?.Value.Trim();
        if (string.IsNullOrEmpty(value))
            errors.Add($"About/About.xml is missing a non-empty <{elementName}> element.");
    }

    private static (bool Preserved, string? Id) ReadPublishedFileId(string modRoot, List<string> warnings)
    {
        var path = Path.Combine(modRoot, "About", "PublishedFileId.txt");
        if (!File.Exists(path))
            return (false, null);

        var text = File.ReadAllText(path).Trim();
        if (text.Length == 0)
        {
            warnings.Add("About/PublishedFileId.txt is empty.");
            return (false, null);
        }

        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            warnings.Add($"About/PublishedFileId.txt contains non-numeric value '{text}'.");
            return (false, null);
        }

        return (true, text);
    }

    private static void ValidatePreviewPng(string modRoot, List<string> errors)
    {
        var previewPath = Path.Combine(modRoot, "About", "Preview.png");
        if (!File.Exists(previewPath))
        {
            errors.Add("About/Preview.png is missing. Steam Workshop requires a preview image (<= 1 MB).");
            return;
        }

        var info = new FileInfo(previewPath);
        if (info.Length > MaxWorkshopPreviewBytes)
        {
            errors.Add(
                $"About/Preview.png is {info.Length} bytes, exceeding the {MaxWorkshopPreviewBytes} byte (1 MB) Steam Workshop limit.");
        }

        if (info.Length < PngSignature.Length)
        {
            errors.Add("About/Preview.png is not a valid PNG file (file too small).");
            return;
        }

        Span<byte> header = stackalloc byte[PngSignature.Length];
        using var stream = File.OpenRead(previewPath);
        var read = stream.Read(header);
        if (read < PngSignature.Length || !header.SequenceEqual(PngSignature))
            errors.Add("About/Preview.png does not have a valid PNG signature (89 50 4E 47).");
    }

    private static void UpdateAboutVersion(XDocument doc, XElement root, string aboutPath, string newVersion)
    {
        var element = root.Element("modVersion");
        if (element is not null)
            element.Value = newVersion;
        else
            root.Add(new XElement("modVersion", newVersion));

        doc.Save(aboutPath);
    }

    private static void UpdateDirectoryBuildProps(string propsPath, string newVersion)
    {
        var doc = XDocument.Load(propsPath, LoadOptions.PreserveWhitespace);
        var versionElements = doc.Descendants("Version").ToList();
        if (versionElements.Count > 0)
        {
            foreach (var element in versionElements)
                element.Value = newVersion;
        }
        else
        {
            var propertyGroup = doc.Root?.Element("PropertyGroup");
            if (propertyGroup is not null)
                propertyGroup.Add(new XElement("Version", newVersion));
            else if (doc.Root is not null)
                doc.Root.Add(new XElement("PropertyGroup", new XElement("Version", newVersion)));
        }

        doc.Save(propsPath);
    }

    private static void UpdateChangelog(string changelogPath, string newVersion, string? note)
    {
        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var body = string.IsNullOrWhiteSpace(note)
            ? $"- Release {newVersion}"
            : $"- {note.Trim()}";
        var section = $"## [{newVersion}] - {date}\n\n{body}\n";

        if (!File.Exists(changelogPath))
        {
            File.WriteAllText(changelogPath, $"# Changelog\n\n{section}", AtomicFile.Utf8NoBom);
            return;
        }

        var existing = File.ReadAllText(changelogPath).Replace("\r\n", "\n");
        string updated;
        if (existing.StartsWith("# ", StringComparison.Ordinal))
        {
            var firstNewline = existing.IndexOf('\n');
            if (firstNewline >= 0)
            {
                var header = existing[..(firstNewline + 1)];
                var rest = existing[(firstNewline + 1)..].TrimStart('\n');
                updated = string.IsNullOrEmpty(rest)
                    ? $"{header}\n{section}"
                    : $"{header}\n{section}\n{rest}";
            }
            else
            {
                updated = $"{existing}\n\n{section}";
            }
        }
        else
        {
            var trimmed = existing.TrimStart('\n');
            updated = string.IsNullOrEmpty(trimmed)
                ? section
                : $"{section}\n{trimmed}";
        }

        File.WriteAllText(changelogPath, updated, AtomicFile.Utf8NoBom);
    }

    private static IReadOnlyList<PlayerFile> CollectReleaseFiles(ModRepo mod)
    {
        var files = new SortedDictionary<string, PlayerFile>(StringComparer.Ordinal);
        foreach (var file in PlayerFiles.List(mod))
        {
            if (!IsWorkshopExcluded(file.Path))
                files[file.Path] = file;
        }

        var publishedIdPath = Path.Combine(mod.Root, "About", "PublishedFileId.txt");
        if (File.Exists(publishedIdPath) && !files.ContainsKey("About/PublishedFileId.txt"))
            files["About/PublishedFileId.txt"] = new PlayerFile("About/PublishedFileId.txt", publishedIdPath);

        return [.. files.Values];
    }

    private static bool IsWorkshopExcluded(string relativePath)
    {
        var fileName = Path.GetFileName(relativePath);
        if (ExcludedFileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase))
            return true;

        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment => ExcludedSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));
    }

    private static void WriteReleaseFolder(string modRoot, string releaseFolder, IReadOnlyList<PlayerFile> files)
    {
        var fullRelease = Path.TrimEndingDirectorySeparator(Path.GetFullPath(releaseFolder));
        var pathRoot = Path.GetPathRoot(fullRelease);
        if (string.IsNullOrEmpty(pathRoot) || string.Equals(fullRelease, Path.TrimEndingDirectorySeparator(pathRoot), PathHelpers.PathComparison))
            throw new SubcoreException($"Refusing to write release output to filesystem root '{fullRelease}'.");

        if (PathHelpers.IsPathWithinRoot(fullRelease, modRoot, allowEqual: true))
            throw new SubcoreException($"Refusing to overwrite mod repository or ancestor directory '{fullRelease}'.");

        var parentDir = Path.GetDirectoryName(fullRelease)
            ?? throw new SubcoreException($"Cannot determine parent directory for release output '{fullRelease}'.");
        Directory.CreateDirectory(parentDir);

        var stagingDir = Path.Combine(parentDir, $".{Path.GetFileName(fullRelease)}.staging.{Guid.NewGuid():N}");
        var backupDir = Path.Combine(parentDir, $".{Path.GetFileName(fullRelease)}.backup.{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(stagingDir);
            foreach (var file in files)
            {
                var dest = Path.Combine(stagingDir, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file.FullPath, dest, overwrite: true);
            }

            if (Directory.Exists(fullRelease))
            {
                Directory.Move(fullRelease, backupDir);
                try
                {
                    Directory.Move(stagingDir, fullRelease);
                }
                catch
                {
                    if (!Directory.Exists(fullRelease) && Directory.Exists(backupDir))
                        Directory.Move(backupDir, fullRelease);
                    throw;
                }

                if (Directory.Exists(backupDir))
                    Directory.Delete(backupDir, recursive: true);
            }
            else
            {
                Directory.Move(stagingDir, fullRelease);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static void WriteDeterministicZip(string zipPath, string folderName, IReadOnlyList<PlayerFile> files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        var partial = $"{zipPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
                {
                    var entry = archive.CreateEntry($"{folderName}/{file.Path}");
                    entry.LastWriteTime = DeterministicTimestamp;
                    using var to = entry.Open();
                    using var from = File.OpenRead(file.FullPath);
                    from.CopyTo(to);
                }
            }

            File.Move(partial, zipPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(partial))
                    File.Delete(partial);
            }
            catch
            {
            }
        }
    }

    private static IReadOnlyList<string> BuildChecklist(
        string releaseFolder,
        string version,
        bool preservedPublishedFileId,
        string? publishedFileId)
    {
        var idStep = preservedPublishedFileId
            ? $"Confirm Steam Workshop updates existing item {publishedFileId} (About/PublishedFileId.txt preserved)."
            : "After first upload, commit the generated About/PublishedFileId.txt back to the repository.";

        return
        [
            "Verify About/Preview.png renders cleanly in-game (<= 1 MB).",
            $"Open RimWorld -> Mods -> Upload to Steam Workshop pointing to: {releaseFolder}",
            idStep,
            $"Verify Workshop description and CHANGELOG.md for v{version}.",
            $"Tag release: git tag v{version}",
        ];
    }

    private static PublishPrepResult Failed(
        string modRoot,
        string packageId,
        string? oldVersion,
        string? newVersion,
        bool preservedPublishedFileId,
        string? publishedFileId,
        IReadOnlyList<string> updatedFiles,
        IReadOnlyList<string> errors,
        IReadOnlyList<string> warnings) =>
        new(
            Ok: false,
            ModRoot: modRoot,
            PackageId: packageId,
            OldVersion: oldVersion,
            NewVersion: newVersion,
            PreservedPublishedFileId: preservedPublishedFileId,
            PublishedFileId: publishedFileId,
            ReleaseFolder: null,
            ZipPath: null,
            FileCount: 0,
            UpdatedFiles: updatedFiles,
            Errors: errors,
            Warnings: warnings,
            Checklist: []);
}
