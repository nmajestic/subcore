using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Build;
using Subcore.Core.Configuration;

namespace Subcore.Core.Scaffold;

public static partial class ModAdoptService
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonWriteOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly HashSet<string> AlwaysKeepNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "Source",
        "Tests",
        "Scenarios",
        "About",
        "LoadFolders.xml",
        "Common",
        "Defs",
        "Patches",
        "Assemblies",
        "Languages",
        "Textures",
        "Sounds",
        "Shaders",
        "Fonts",
        "Themes",
        "IconPacks",
        "art",
        "LICENSE",
        "LICENSE.md",
        "LICENSE.txt",
        "CHANGELOG.md",
        "global.json",
        "Directory.Build.props",
        "Directory.Packages.props",
        ".editorconfig",
        ".github",
        "t3.json",
    };

    private static readonly HashSet<string> KnownWipeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CLAUDE.md",
        "GEMINI.md",
        "AGENTS.md",
        ".claude",
        ".agents",
        ".gemini",
        ".record",
        ".cursor",
        ".windsurf",
        "build.cs",
        "build.sh",
        "build.ps1",
        "deploy.sh",
        "deploy.ps1",
        "scripts",
        "docs",
        "README.md",
        "subcore.json",
        "artifacts",
        "bin",
        "obj",
        ".subcore-deploy.json",
        ".gitignore",
    };

    private static readonly string[] RootContentFolders =
    [
        "Defs",
        "Patches",
        "Assemblies",
        "Languages",
        "Textures",
        "Sounds",
    ];

    private static readonly string[] SkippedSourceFolders = ["bin", "obj", "artifacts"];

    public static ModAdoptResult Adopt(ModAdoptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var repoRoot = string.IsNullOrWhiteSpace(request.RepoRoot)
            ? string.Empty
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.RepoRoot));

        var aboutPath = Path.Combine(repoRoot, "About", "About.xml");
        if (string.IsNullOrEmpty(repoRoot) || !Directory.Exists(repoRoot) || !File.Exists(aboutPath))
        {
            return Failure(
                repoRoot,
                request.DryRun,
                $"Folder '{repoRoot}' is not a RimWorld mod repo (missing About/About.xml).");
        }

        if (!TryReadAbout(aboutPath, out var aboutDoc, out var metadata, out var aboutError))
            return Failure(repoRoot, request.DryRun, aboutError!);

        var hasGit = Directory.Exists(Path.Combine(repoRoot, ".git")) || File.Exists(Path.Combine(repoRoot, ".git"));
        if (hasGit)
        {
            var status = RunGit(repoRoot, "status", "--porcelain");
            if (status.ExitCode != 0)
                return Failure(repoRoot, request.DryRun, $"Failed to check git status: {status.Error}", metadata.PackageId);

            if (!string.IsNullOrWhiteSpace(status.Output))
            {
                return Failure(
                    repoRoot,
                    request.DryRun,
                    "Repository has uncommitted changes. Commit or stash them before running subcore adopt.",
                    metadata.PackageId);
            }
        }

        var keepOverrides = BuildKeepSet(request.KeepPaths);
        var plan = new List<AdoptPlanItem>();
        var unknownItems = new List<string>();

        foreach (var entry in Directory.EnumerateFileSystemEntries(repoRoot)
                     .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(entry);
            var isDir = Directory.Exists(entry);
            var item = ClassifyTopLevelEntry(name, isDir, keepOverrides, request.WipeUnknown);
            plan.Add(item);

            if (item.Classification is "unknown_kept" or "unknown_wipe")
                unknownItems.Add(item.RelativePath);
        }

        T3PresetResult? t3Plan = null;
        if (request.T3)
        {
            try
            {
                t3Plan = T3PresetGenerator.ValidateOrPlan(repoRoot, overwrite: false);
            }
            catch (SubcoreException ex)
            {
                return Failure(repoRoot, request.DryRun, ex.Message, metadata.PackageId);
            }
        }

        var warnings = new List<string>();
        if (request.DryRun || !request.Confirm)
        {
            if (!request.DryRun && !request.Confirm)
                warnings.Add("Adoption was not confirmed; returning dry-run plan without modifying disk.");

            IReadOnlyList<string> dryRunRegenerated = t3Plan is { Changed: true }
                ? [T3PresetGenerator.FileName]
                : [];

            return new ModAdoptResult(
                Ok: true,
                RepoRoot: repoRoot,
                PackageId: metadata.PackageId,
                DryRun: request.DryRun,
                BranchName: null,
                Plan: plan,
                DeletedPaths: [],
                UnknownTopLevelItems: unknownItems,
                RegeneratedFiles: dryRunRegenerated,
                Warnings: warnings,
                Error: null);
        }

        var loadFoldersPath = Path.Combine(repoRoot, "LoadFolders.xml");
        if (File.Exists(loadFoldersPath))
        {
            try
            {
                _ = XmlHelpers.LoadSafe(loadFoldersPath);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException)
            {
                return Failure(repoRoot, request.DryRun, $"Invalid LoadFolders.xml: {ex.Message}", metadata.PackageId);
            }
        }

        string? branchName = null;
        if (hasGit)
        {
            if (string.IsNullOrWhiteSpace(request.BranchName))
                return Failure(repoRoot, request.DryRun, "BranchName cannot be empty.", metadata.PackageId);

            var branchCheck = RunGit(repoRoot, "show-ref", "--verify", "--quiet", $"refs/heads/{request.BranchName}");
            if (branchCheck.ExitCode == 0)
            {
                return Failure(
                    repoRoot,
                    request.DryRun,
                    $"Branch '{request.BranchName}' already exists. Delete or rename it before running subcore adopt.",
                    metadata.PackageId);
            }

            var checkout = RunGit(repoRoot, "checkout", "-b", request.BranchName);
            if (checkout.ExitCode != 0)
            {
                return Failure(
                    repoRoot,
                    request.DryRun,
                    $"Failed to create branch '{request.BranchName}': {checkout.Error}",
                    metadata.PackageId);
            }

            branchName = request.BranchName;
        }

        var deletedPaths = new List<string>();
        foreach (var item in plan)
        {
            if (item.Classification is not ("wipe_known" or "unknown_wipe"))
                continue;

            var fullPath = Path.Combine(repoRoot, item.RelativePath);
            if (Directory.Exists(fullPath))
            {
                Directory.Delete(fullPath, recursive: true);
                deletedPaths.Add(item.RelativePath);
            }
            else if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                deletedPaths.Add(item.RelativePath);
            }
        }

        var regeneratedFiles = new List<string>();
        EnsureAboutSupports17(aboutDoc!, aboutPath, regeneratedFiles, warnings);
        EnsureLoadFolders(repoRoot, regeneratedFiles);
        NormalizeCSharpSetup(repoRoot, request, regeneratedFiles, warnings);
        WriteStandardFiles(repoRoot, metadata, regeneratedFiles, request.GlobalModels);

        if (request.T3)
        {
            try
            {
                var t3Result = T3PresetGenerator.Apply(repoRoot, overwrite: false);
                if (t3Result.Changed)
                    regeneratedFiles.Add(T3PresetGenerator.FileName);
            }
            catch (SubcoreException ex)
            {
                return Failure(repoRoot, request.DryRun, ex.Message, metadata.PackageId);
            }
        }

        return new ModAdoptResult(
            Ok: true,
            RepoRoot: repoRoot,
            PackageId: metadata.PackageId,
            DryRun: false,
            BranchName: branchName,
            Plan: plan,
            DeletedPaths: deletedPaths,
            UnknownTopLevelItems: unknownItems,
            RegeneratedFiles: regeneratedFiles,
            Warnings: warnings,
            Error: null);
    }

    public static string FormatReport(ModAdoptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        if (!result.Ok)
        {
            sb.AppendLine($"subcore adopt failed: {result.Error}");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine($"Repository: {result.RepoRoot}");
        if (!string.IsNullOrEmpty(result.PackageId))
            sb.AppendLine($"Package ID: {result.PackageId}");

        sb.AppendLine(result.DryRun
            ? "Mode: Dry-run (no files modified)"
            : $"Mode: Adopted{(result.BranchName is not null ? $" on branch '{result.BranchName}'" : string.Empty)}");

        var keepCount = result.Plan.Count(p => p.Classification == "keep");
        var wipeCount = result.Plan.Count(p => p.Classification == "wipe_known");
        sb.AppendLine($"Plan: {keepCount} keep, {wipeCount} wipe_known, {result.UnknownTopLevelItems.Count} unknown");

        foreach (var item in result.Plan)
            sb.AppendLine($"  [{item.Classification}] {item.RelativePath} - {item.Reason}");

        if (result.DeletedPaths.Count > 0)
        {
            sb.AppendLine("Deleted:");
            foreach (var path in result.DeletedPaths)
                sb.AppendLine($"  - {path}");
        }

        if (result.RegeneratedFiles.Count > 0)
        {
            sb.AppendLine("Regenerated:");
            foreach (var path in result.RegeneratedFiles)
                sb.AppendLine($"  - {path}");
        }

        if (result.Warnings.Count > 0)
        {
            sb.AppendLine("Warnings:");
            foreach (var warning in result.Warnings)
                sb.AppendLine($"  ! {warning}");
        }

        return sb.ToString().TrimEnd();
    }

    private static AdoptPlanItem ClassifyTopLevelEntry(
        string name,
        bool isDir,
        HashSet<string> keepOverrides,
        bool wipeUnknown)
    {
        if (keepOverrides.Contains(name))
            return new AdoptPlanItem(name, "keep", "Explicitly preserved via keep paths.");

        if (AlwaysKeepNames.Contains(name))
            return new AdoptPlanItem(name, "keep", "Core mod or repository file in keep allowlist.");

        if (isDir && VersionFolderRegex().IsMatch(name))
            return new AdoptPlanItem(name, "keep", "RimWorld version folder.");

        if (!isDir && (name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)))
        {
            return new AdoptPlanItem(name, "keep", "Solution file.");
        }

        if (KnownWipeNames.Contains(name))
            return new AdoptPlanItem(name, "wipe_known", "Legacy setup or generated artifact to wipe.");

        return wipeUnknown
            ? new AdoptPlanItem(name, "unknown_wipe", "Unrecognized top-level item marked for deletion (wipe-unknown enabled).")
            : new AdoptPlanItem(name, "unknown_kept", "Unrecognized top-level item preserved by default.");
    }

    private static HashSet<string> BuildKeepSet(IReadOnlyList<string>? keepPaths)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (keepPaths is null)
            return set;

        foreach (var raw in keepPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var normalized = raw.Trim().Replace('\\', '/').TrimStart('.', '/').TrimEnd('/');
            if (normalized.Length > 0)
                set.Add(normalized);
        }

        return set;
    }

    private static bool TryReadAbout(
        string aboutPath,
        out XDocument? doc,
        out ModMetadata metadata,
        out string? error)
    {
        doc = null;
        metadata = default;
        error = null;

        try
        {
            doc = XDocument.Load(aboutPath);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            error = $"Could not read {aboutPath}: {ex.Message}";
            return false;
        }

        var root = doc.Root;
        if (root is null)
        {
            error = $"{aboutPath} is empty.";
            return false;
        }

        var packageId = ElementText(root, "packageId");
        if (string.IsNullOrWhiteSpace(packageId))
        {
            error = $"{aboutPath} has no packageId.";
            return false;
        }

        var name = ElementText(root, "name") ?? packageId;
        var author = ElementText(root, "author") ?? "Unknown";
        var description = ElementText(root, "description") ?? string.Empty;

        metadata = new ModMetadata(packageId, name, author, description);
        return true;
    }

    private static void EnsureAboutSupports17(
        XDocument aboutDoc,
        string aboutPath,
        List<string> regeneratedFiles,
        List<string> warnings)
    {
        var root = aboutDoc.Root!;
        var supportedVersions = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals("supportedVersions", StringComparison.OrdinalIgnoreCase));

        if (supportedVersions is null)
        {
            supportedVersions = new XElement("supportedVersions", new XElement("li", "1.7"));
            root.Add(supportedVersions);
            SaveXml(aboutPath, aboutDoc);
            regeneratedFiles.Add("About/About.xml");
            warnings.Add("Added <supportedVersions> with 1.7 to About/About.xml.");
            return;
        }

        var has17 = supportedVersions.Elements()
            .Any(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase)
                && e.Value.Trim().Equals("1.7", StringComparison.Ordinal));

        if (!has17)
        {
            supportedVersions.Add(new XElement("li", "1.7"));
            SaveXml(aboutPath, aboutDoc);
            regeneratedFiles.Add("About/About.xml");
            warnings.Add("Added <li>1.7</li> to About/About.xml <supportedVersions>.");
        }
    }

    private static void EnsureLoadFolders(string repoRoot, List<string> regeneratedFiles)
    {
        var loadFoldersPath = Directory.GetFiles(repoRoot)
            .FirstOrDefault(f => Path.GetFileName(f).Equals("LoadFolders.xml", StringComparison.OrdinalIgnoreCase))
            ?? Path.Combine(repoRoot, "LoadFolders.xml");

        var hasRootContent = RootContentFolders.Any(f => Directory.Exists(Path.Combine(repoRoot, f)));

        if (!File.Exists(loadFoldersPath))
        {
            var v17 = new XElement("v1.7");
            if (hasRootContent)
                v17.Add(new XElement("li", "/"));
            v17.Add(new XElement("li", "1.7"));

            var doc = new XDocument(new XElement("loadFolders", v17));
            SaveXml(loadFoldersPath, doc);
            regeneratedFiles.Add("LoadFolders.xml");
            return;
        }

        var existingDoc = XDocument.Load(loadFoldersPath);
        var root = existingDoc.Root ?? new XElement("loadFolders");
        if (existingDoc.Root is null)
            existingDoc.Add(root);

        var hasV17 = root.Elements()
            .Any(e => e.Name.LocalName.Equals("v1.7", StringComparison.OrdinalIgnoreCase));

        if (!hasV17)
        {
            var v17 = new XElement("v1.7");
            if (hasRootContent)
                v17.Add(new XElement("li", "/"));
            v17.Add(new XElement("li", "1.7"));

            root.Add(v17);
            SaveXml(loadFoldersPath, existingDoc);
            regeneratedFiles.Add(Path.GetFileName(loadFoldersPath));
        }
    }

    private static void NormalizeCSharpSetup(
        string repoRoot,
        ModAdoptRequest request,
        List<string> regeneratedFiles,
        List<string> warnings)
    {
        var sourceDir = Path.Combine(repoRoot, "Source");
        if (!Directory.Exists(sourceDir))
            return;

        var csprojFiles = FindProjects(sourceDir).OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (csprojFiles.Count == 0)
            return;

        var propsContent = """
            <Project>

              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>latest</LangVersion>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
              </PropertyGroup>

              <Import Project="Directory.Build.local.props" Condition="Exists('Directory.Build.local.props')" />

            </Project>
            """;
        WriteTextFile(Path.Combine(repoRoot, "Directory.Build.props"), propsContent + "\n");
        regeneratedFiles.Add("Directory.Build.props");

        var targetAssembliesDir = Path.Combine(repoRoot, "1.7", "Assemblies");
        foreach (var csproj in csprojFiles)
        {
            var relCsproj = Path.GetRelativePath(repoRoot, csproj).Replace('\\', '/');
            XDocument doc;
            try
            {
                doc = XDocument.Load(csproj);
            }
            catch (Exception ex) when (ex is XmlException or IOException)
            {
                warnings.Add($"Could not inspect '{relCsproj}': {ex.Message}");
                continue;
            }

            var root = doc.Root;
            if (root is null)
                continue;

            var modified = false;
            var expectedOutput = Path.GetRelativePath(Path.GetDirectoryName(csproj)!, targetAssembliesDir)
                .Replace('\\', '/')
                .TrimEnd('/') + "/";

            var outputPathEl = root.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("OutputPath", StringComparison.OrdinalIgnoreCase));
            if (outputPathEl is not null && !outputPathEl.Value.Trim().Equals(expectedOutput, StringComparison.Ordinal))
            {
                outputPathEl.Value = expectedOutput;
                modified = true;
            }

            if (modified)
            {
                SaveXml(csproj, doc);
                regeneratedFiles.Add(relCsproj);
            }

            var packageRefs = root.Descendants()
                .Where(e => e.Name.LocalName.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var hasKrafsRef = packageRefs.Any(e =>
                string.Equals(e.Attribute("Include")?.Value, "Krafs.Rimworld.Ref", StringComparison.OrdinalIgnoreCase));
            var hasRimWorldDir = doc.ToString().Contains("$(RimWorldDir)", StringComparison.OrdinalIgnoreCase);

            if (!hasKrafsRef && !hasRimWorldDir)
            {
                warnings.Add(
                    $"'{relCsproj}' does not reference Krafs.Rimworld.Ref ({request.RimWorldRefVersion}) or conditional $(RimWorldDir); manual .csproj migration recommended.");
            }
            else if (hasKrafsRef)
            {
                var krafsEl = packageRefs.First(e =>
                    string.Equals(e.Attribute("Include")?.Value, "Krafs.Rimworld.Ref", StringComparison.OrdinalIgnoreCase));
                var version = krafsEl.Attribute("Version")?.Value;
                if (!string.Equals(version, request.RimWorldRefVersion, StringComparison.Ordinal))
                {
                    warnings.Add(
                        $"'{relCsproj}' references Krafs.Rimworld.Ref {version ?? "(unspecified)"}; recommend updating to {request.RimWorldRefVersion}.");
                }
            }

            var referencesHarmony = root.Descendants()
                .Any(e => (e.Name.LocalName.Equals("Reference", StringComparison.OrdinalIgnoreCase)
                        || e.Name.LocalName.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                    && (e.Attribute("Include")?.Value?.Contains("Harmony", StringComparison.OrdinalIgnoreCase) ?? false));
            var hasHarmonyRef = packageRefs.Any(e =>
                string.Equals(e.Attribute("Include")?.Value, "Lib.Harmony.Ref", StringComparison.OrdinalIgnoreCase));

            if (referencesHarmony && !hasHarmonyRef)
            {
                warnings.Add(
                    $"'{relCsproj}' references Harmony directly; recommend switching to Lib.Harmony.Ref ({request.HarmonyRefVersion}) with ExcludeAssets=\"runtime\".");
            }

            var tfm = root.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
                ?.Value.Trim();
            if (!string.IsNullOrEmpty(tfm) && !tfm.Equals("net10.0", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"'{relCsproj}' targets '{tfm}'; recommend migrating to net10.0.");
            }
        }
    }

    private static void WriteStandardFiles(
        string repoRoot,
        ModMetadata metadata,
        List<string> regeneratedFiles,
        ModelsConfig? globalModels)
    {
        var gitignore = """
            bin/
            obj/
            artifacts/
            .vs/
            .vscode/
            *.user
            *.suo
            Directory.Build.local.props
            .subcore-deploy.json
            """;
        WriteTextFile(Path.Combine(repoRoot, ".gitignore"), gitignore + "\n");
        regeneratedFiles.Add(".gitignore");

        var ciWorkflow = """
            name: CI

            on:
              push:
                branches: [main, master]
              pull_request:

            jobs:
              check:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/checkout@v4
                  - uses: actions/setup-dotnet@v4
                    with:
                      dotnet-version: "10.0.x"
                  - name: Run subcore check
                    run: subcore check
            """;
        WriteTextFile(Path.Combine(repoRoot, ".github", "workflows", "ci.yml"), ciWorkflow + "\n");
        regeneratedFiles.Add(".github/workflows/ci.yml");

        var descriptionBlock = string.IsNullOrWhiteSpace(metadata.Description)
            ? $"A RimWorld 1.7 mod (`{metadata.PackageId}`) by {metadata.Author}."
            : metadata.Description;

        var readme = $"""
            # {metadata.Name}

            {descriptionBlock}

            - **Package ID:** `{metadata.PackageId}`
            - **Author:** {metadata.Author}
            - **RimWorld Version:** 1.7

            ## Disclaimer

            RimWorld is a trademark of Ludeon Studios. This mod is an unofficial fan-made project and is not affiliated with, endorsed by, or supported by Ludeon Studios.
            """;
        WriteTextFile(Path.Combine(repoRoot, "README.md"), readme + "\n");
        regeneratedFiles.Add("README.md");

        var docDescription = string.IsNullOrWhiteSpace(metadata.Description)
            ? $"Documentation for {metadata.Name}."
            : metadata.Description.Replace("\r", string.Empty).Replace("\n", " ").Trim();

        var docsIndex = $"""
            ---
            title: {EscapeYaml(metadata.Name)}
            description: {EscapeYaml(docDescription)}
            ---

            ## Overview

            {metadata.Name} (`{metadata.PackageId}`) is a RimWorld 1.7 mod by {metadata.Author}.
            """;
        WriteTextFile(Path.Combine(repoRoot, "docs", "index.md"), docsIndex + "\n");
        regeneratedFiles.Add("docs/index.md");

        var docsGettingStarted = $"""
            ---
            title: Getting Started
            description: {EscapeYaml($"How to install and use {metadata.Name}.")}
            ---

            ## Installation

            Subscribe on Steam Workshop or place the mod folder in your RimWorld `Mods` directory.
            """;
        WriteTextFile(Path.Combine(repoRoot, "docs", "guides", "getting-started.md"), docsGettingStarted + "\n");
        regeneratedFiles.Add("docs/guides/getting-started.md");

        var docsSlug = Slugify(metadata.PackageId);
        var subcoreJson = JsonSerializer.Serialize(new { docs_slug = docsSlug }, JsonWriteOptions);
        WriteTextFile(Path.Combine(repoRoot, "subcore.json"), subcoreJson + "\n");
        regeneratedFiles.Add("subcore.json");

        var agentsResult = AgentsFileGenerator.Init(new AgentsRequest(
            TargetDir: repoRoot,
            Overwrite: false,
            GlobalModels: globalModels));
        if (agentsResult.Ok)
        {
            regeneratedFiles.Add("AGENTS.md");
            foreach (var shim in agentsResult.Shims)
            {
                if (shim.Status is AgentsShimStatus.Created or AgentsShimStatus.Updated or AgentsShimStatus.UpToDate)
                    regeneratedFiles.Add(shim.RelativePath);
            }
        }
    }

    private static IEnumerable<string> FindProjects(string folder)
    {
        return Directory.GetFiles(folder, "*.csproj").Concat(
            Directory.GetDirectories(folder)
                .Where(dir => !Path.GetFileName(dir).StartsWith('.')
                    && !SkippedSourceFolders.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase))
                .SelectMany(FindProjects));
    }

    private static string Slugify(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastDash = false;
        foreach (var ch in value.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private static string EscapeYaml(string value)
    {
        var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"\"{escaped}\"";
    }

    private static string? ElementText(XElement root, string name)
    {
        var el = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
        var value = el?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static void SaveXml(string path, XDocument doc)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = true,
            NewLineChars = "\n",
            OmitXmlDeclaration = false,
        };
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var writer = XmlWriter.Create(path, settings);
        doc.Save(writer);
    }

    private static void WriteTextFile(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var normalized = content.Replace("\r\n", "\n");
        File.WriteAllText(path, normalized, Utf8NoBom);
    }

    private static GitResult RunGit(string workingDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        try
        {
            using var process = ChildProcess.StartWithoutInput(psi)
                ?? throw new InvalidOperationException("Failed to start git process.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                process.WaitForExit();
                return new GitResult(-1, string.Empty, "git command timed out after 30s.");
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            return new GitResult(process.ExitCode, stdout.Trim(), stderr.Trim());
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new GitResult(-1, string.Empty, ex.Message);
        }
    }

    private static ModAdoptResult Failure(
        string repoRoot,
        bool dryRun,
        string error,
        string? packageId = null) =>
        new(
            Ok: false,
            RepoRoot: repoRoot,
            PackageId: packageId,
            DryRun: dryRun,
            BranchName: null,
            Plan: [],
            DeletedPaths: [],
            UnknownTopLevelItems: [],
            RegeneratedFiles: [],
            Warnings: [],
            Error: error);

    [GeneratedRegex(@"^\d+\.\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionFolderRegex();

    private readonly record struct ModMetadata(string PackageId, string Name, string Author, string Description);

    private readonly record struct GitResult(int ExitCode, string Output, string Error);
}
