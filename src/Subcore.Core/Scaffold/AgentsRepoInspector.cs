using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Core.Scaffold;

internal static class AgentsRepoInspector
{
    private static readonly string[] SkippedSourceFolders = ["bin", "obj", "artifacts"];

    internal static WorkspaceProfile InspectWorkspace(string workspaceRoot, IReadOnlyList<string>? ignoreProjects = null)
    {
        var root = AgentsFileGenerator.NormalizeDir(workspaceRoot);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            throw new SubcoreException($"Workspace directory '{workspaceRoot}' does not exist.");

        var ignoreSet = new HashSet<string>(ignoreProjects ?? [], StringComparer.OrdinalIgnoreCase);
        var mods = new List<ModRepoProfile>();
        var ignored = new List<string>();

        foreach (var dir in Directory.GetDirectories(root).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.'))
                continue;

            if (!ModRepo.IsRepo(dir))
                continue;

            if (ignoreSet.Contains(name))
            {
                ignored.Add(name);
                continue;
            }

            if (TryInspectMod(dir, out var modProfile, out _))
                mods.Add(modProfile!);
        }

        var workspaceName = Path.GetFileName(root);
        if (string.IsNullOrWhiteSpace(workspaceName))
            workspaceName = "RimWorld Mod Workspace";

        return new WorkspaceProfile(root, workspaceName, mods, ignored);
    }

    internal static bool TryInspectMod(string modRoot, out ModRepoProfile? profile, out string? error)
    {
        profile = null;
        error = null;

        var root = AgentsFileGenerator.NormalizeDir(modRoot);
        var aboutPath = Path.Combine(root, "About", "About.xml");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || !File.Exists(aboutPath))
        {
            error = $"Folder '{root}' is not a RimWorld mod repo (missing About/About.xml).";
            return false;
        }

        XDocument aboutDoc;
        try
        {
            aboutDoc = XDocument.Load(aboutPath);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            error = $"Could not read {aboutPath}: {ex.Message}";
            return false;
        }

        var aboutRoot = aboutDoc.Root;
        if (aboutRoot is null)
        {
            error = $"{aboutPath} is empty.";
            return false;
        }

        var packageId = ElementText(aboutRoot, "packageId");
        if (string.IsNullOrWhiteSpace(packageId))
        {
            error = $"{aboutPath} has no packageId.";
            return false;
        }

        var name = ElementText(aboutRoot, "name") ?? packageId;
        var author = ElementText(aboutRoot, "author");
        var supportedVersions = ReadListValues(aboutRoot, "supportedVersions");
        var deps = ReadDependencies(aboutRoot);

        var loadFoldersPath = Directory.GetFiles(root)
            .FirstOrDefault(f => Path.GetFileName(f).Equals("LoadFolders.xml", StringComparison.OrdinalIgnoreCase));
        var hasLoadFolders = loadFoldersPath is not null;
        var loadFoldersV17 = hasLoadFolders ? ReadLoadFoldersV17(loadFoldersPath!) : [];

        var sourceDir = Path.Combine(root, "Source");
        var csprojFullPaths = Directory.Exists(sourceDir)
            ? FindProjects(sourceDir).OrderBy(p => p, StringComparer.Ordinal).ToList()
            : [];

        var csprojRelPaths = new List<string>(csprojFullPaths.Count);
        var assemblyNames = new List<string>(csprojFullPaths.Count);
        var hasHarmonyRef = deps.Any(d => d.Equals(ModScaffoldGenerator.HarmonyPackageId, StringComparison.OrdinalIgnoreCase));

        foreach (var csproj in csprojFullPaths)
        {
            var rel = Path.GetRelativePath(root, csproj).Replace('\\', '/');
            csprojRelPaths.Add(rel);
            InspectCsproj(csproj, out var asmName, out var refsHarmony);
            assemblyNames.Add(asmName);
            if (refsHarmony)
                hasHarmonyRef = true;
        }

        var hasCSharp = csprojRelPaths.Count > 0;
        var kind = hasHarmonyRef && hasCSharp
            ? ModTemplateKind.Harmony
            : hasCSharp
                ? ModTemplateKind.CSharp
                : ModTemplateKind.Xml;

        var hasDefs = Directory.Exists(Path.Combine(root, "1.7", "Defs")) || Directory.Exists(Path.Combine(root, "Defs"));
        var hasPatches = Directory.Exists(Path.Combine(root, "1.7", "Patches")) || Directory.Exists(Path.Combine(root, "Patches"));
        var hasScenarios = Directory.Exists(Path.Combine(root, "Scenarios"));
        var hasDocs = Directory.Exists(Path.Combine(root, "docs"));
        var testsDir = Path.Combine(root, "Tests");
        var hasTests = Directory.Exists(testsDir) && FindProjects(testsDir).Any();

        var subcoreJsonPath = Path.Combine(root, ModConfig.FileName);
        var hasSubcoreJson = File.Exists(subcoreJsonPath);
        ModConfig? modConfig = null;
        if (hasSubcoreJson)
        {
            try
            {
                modConfig = ConfigFile.Load<ModConfig>(subcoreJsonPath);
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                return false;
            }
        }

        profile = new ModRepoProfile(
            Root: root,
            FolderName: Path.GetFileName(root),
            PackageId: packageId,
            Name: name,
            Author: author,
            SupportedVersions: supportedVersions,
            Dependencies: deps,
            Kind: kind,
            HasLoadFolders: hasLoadFolders,
            LoadFoldersV17: loadFoldersV17,
            CsprojPaths: csprojRelPaths,
            AssemblyNames: assemblyNames,
            HasDefs: hasDefs,
            HasPatches: hasPatches,
            HasScenarios: hasScenarios,
            HasDocs: hasDocs,
            HasTests: hasTests,
            HasSubcoreJson: hasSubcoreJson,
            DocsSlug: modConfig?.DocsSlug,
            TestProfile: modConfig?.TestProfile,
            ModModels: modConfig?.Models);
        return true;
    }

    private static void InspectCsproj(string csprojPath, out string assemblyName, out bool referencesHarmony)
    {
        assemblyName = Path.GetFileNameWithoutExtension(csprojPath);
        referencesHarmony = false;

        try
        {
            var doc = XDocument.Load(csprojPath);
            var root = doc.Root;
            if (root is null)
                return;

            var asmEl = root.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("AssemblyName", StringComparison.OrdinalIgnoreCase));
            if (asmEl is not null && !string.IsNullOrWhiteSpace(asmEl.Value))
                assemblyName = asmEl.Value.Trim();

            referencesHarmony = root.Descendants().Any(e =>
            {
                var local = e.Name.LocalName;
                if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase)
                    || local.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var include = e.Attribute("Include")?.Value ?? string.Empty;
                    var hintPath = e.Attribute("HintPath")?.Value
                        ?? e.Elements().FirstOrDefault(c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase))?.Value
                        ?? string.Empty;

                    return ContainsHarmonyToken(include) || ContainsHarmonyToken(hintPath);
                }

                return false;
            });
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool ContainsHarmonyToken(string value) =>
        value.Contains("Lib.Harmony", StringComparison.OrdinalIgnoreCase)
        || value.Contains("0Harmony", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ReadLoadFoldersV17(string loadFoldersPath)
    {
        try
        {
            var doc = XDocument.Load(loadFoldersPath);
            var v17 = doc.Root?.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals("v1.7", StringComparison.OrdinalIgnoreCase));
            if (v17 is null)
                return [];

            return v17.Elements()
                .Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value.Trim())
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> ReadDependencies(XElement aboutRoot)
    {
        var deps = new List<string>();
        var modDeps = aboutRoot.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals("modDependencies", StringComparison.OrdinalIgnoreCase));
        if (modDeps is not null)
        {
            foreach (var li in modDeps.Elements().Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase)))
            {
                var pkg = ElementText(li, "packageId");
                if (!string.IsNullOrWhiteSpace(pkg) && !deps.Contains(pkg, StringComparer.OrdinalIgnoreCase))
                    deps.Add(pkg);
            }
        }

        return deps;
    }

    private static IReadOnlyList<string> ReadListValues(XElement root, string elementName)
    {
        var el = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(elementName, StringComparison.OrdinalIgnoreCase));
        if (el is null)
            return [];

        return el.Elements()
            .Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<string> FindProjects(string folder)
    {
        return Directory.GetFiles(folder, "*.csproj").Concat(
            Directory.GetDirectories(folder)
                .Where(dir => !Path.GetFileName(dir).StartsWith('.')
                    && !SkippedSourceFolders.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase))
                .SelectMany(FindProjects));
    }

    private static string? ElementText(XElement root, string name)
    {
        var el = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
        var value = el?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
