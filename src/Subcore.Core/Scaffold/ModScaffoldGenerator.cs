using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Build;

namespace Subcore.Core.Scaffold;

public static partial class ModScaffoldGenerator
{
    public const string DefaultRimWorldRefVersion = ScaffoldDefaults.RimWorldRefVersion;
    public const string DefaultHarmonyRefVersion = ScaffoldDefaults.HarmonyRefVersion;
    public const string HarmonyPackageId = ScaffoldDefaults.HarmonyPackageId;
    public const string LudeonEulaDisclaimer =
        "RimWorld is a trademark of Ludeon Studios. This mod is an unofficial community creation and is not endorsed by or affiliated with Ludeon Studios.";

    public static ModScaffoldResult Generate(ModScaffoldRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var modRoot = string.IsNullOrWhiteSpace(request.OutputDir)
            ? string.Empty
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutputDir));

        if (Validate(request, modRoot) is { } error)
            return Fail(modRoot, request, error);

        var id = SanitizeIdentifier(request.Name);
        var description = string.IsNullOrWhiteSpace(request.Description)
            ? $"{request.Name.Trim()} by {request.Author.Trim()}."
            : request.Description.Trim();
        var slug = ToKebabSlug(request.Name);

        var createdFiles = new List<string>();
        var warnings = new List<string>();

        Directory.CreateDirectory(modRoot);
        Directory.CreateDirectory(Path.Combine(modRoot, ScaffoldDefaults.RimWorldVersion, "Patches"));
        Directory.CreateDirectory(Path.Combine(modRoot, ScaffoldDefaults.RimWorldVersion, "Textures"));

        WriteXml(modRoot, "About/About.xml", BuildAboutXml(request, description), createdFiles);
        WriteXml(modRoot, "LoadFolders.xml", BuildLoadFoldersXml(), createdFiles);
        WriteXml(modRoot, $"{ScaffoldDefaults.RimWorldVersion}/Defs/ThingDefs_Items/ExampleItem.xml", BuildExampleItemXml(id), createdFiles);
        WriteXml(modRoot, $"{ScaffoldDefaults.RimWorldVersion}/Languages/English/Keyed/Keys.xml", BuildKeysXml(id, request.Name.Trim()), createdFiles);

        WriteText(modRoot, ".gitignore", BuildGitIgnore(), createdFiles);
        WriteText(modRoot, "README.md", BuildReadme(request.Name.Trim(), description), createdFiles);
        WriteText(modRoot, "docs/index.md", BuildDocsIndex(request.Name.Trim(), description), createdFiles);
        WriteText(modRoot, "docs/guides/getting-started.md", BuildDocsGettingStarted(request.Name.Trim(), request.Template), createdFiles);
        WriteText(modRoot, "subcore.json", $"{{ \"docs_slug\": \"{slug}\" }}\n", createdFiles);

        if (request.Template is ModTemplateKind.CSharp or ModTemplateKind.Harmony)
        {
            WriteText(modRoot, "Directory.Build.props", BuildDirectoryBuildProps(), createdFiles);
            WriteText(modRoot, $"Source/{id}/{id}.csproj", BuildCsproj(request, id), createdFiles);
            WriteText(modRoot, $"Source/{id}/ModEntry.cs", BuildModEntry(request, id), createdFiles);

            if (request.Template == ModTemplateKind.Harmony)
            {
                WriteText(modRoot, $"Source/{id}/Patches/GameFinalizeInitPatch.cs", BuildFinalizeInitPatch(id), createdFiles);
            }
        }

        var agentsResult = AgentsFileGenerator.Init(new AgentsRequest(
            TargetDir: modRoot,
            Overwrite: true,
            GlobalModels: request.GlobalModels));
        if (agentsResult.Ok)
        {
            createdFiles.Add("AGENTS.md");
            foreach (var shim in agentsResult.Shims)
                createdFiles.Add(shim.RelativePath);
        }
        else if (!string.IsNullOrEmpty(agentsResult.Error))
        {
            warnings.Add($"Could not generate AGENTS.md: {agentsResult.Error}");
        }

        if (request.T3)
        {
            T3PresetGenerator.Apply(modRoot, overwrite: request.Overwrite);
            createdFiles.Add(T3PresetGenerator.FileName);
        }

        var gitInitialized = false;
        if (request.InitGit)
            gitInitialized = TryInitGit(modRoot, warnings);

        return new ModScaffoldResult(
            Ok: true,
            ModRoot: modRoot,
            PackageId: request.PackageId.Trim(),
            Template: request.Template,
            CreatedFiles: createdFiles,
            GitInitialized: gitInitialized,
            Warnings: warnings,
            Error: null);
    }

    public static string SanitizeIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Mod";

        var builder = new StringBuilder(name.Length);
        var capitalizeNext = true;

        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(capitalizeNext ? char.ToUpperInvariant(ch) : ch);
                capitalizeNext = false;
            }
            else
            {
                capitalizeNext = true;
            }
        }

        if (builder.Length == 0)
            return "Mod";

        if (char.IsDigit(builder[0]))
            builder.Insert(0, '_');

        return builder.ToString();
    }

    public static string SuggestPackageId(string author, string name)
    {
        var authorPart = ToPackageSegment(author, "author");
        var namePart = ToPackageSegment(name, "mod");
        return $"{authorPart}.{namePart}";
    }

    private static string? Validate(ModScaffoldRequest request, string modRoot)
    {
        if (string.IsNullOrWhiteSpace(request.OutputDir))
            return "Output directory is required.";

        if (string.IsNullOrWhiteSpace(request.Name))
            return "Mod name is required.";

        if (string.IsNullOrWhiteSpace(request.Author))
            return "Mod author is required.";

        if (string.IsNullOrWhiteSpace(request.PackageId) || !PackageIdRegex().IsMatch(request.PackageId.Trim()))
            return $"Package ID '{request.PackageId}' is invalid. It must match ^[a-zA-Z0-9]+(\\.[a-zA-Z0-9]+)+$ (for example, 'author.modname').";

        if (request.Template is ModTemplateKind.CSharp or ModTemplateKind.Harmony && string.IsNullOrWhiteSpace(request.RimWorldRefVersion))
            return "RimWorld reference version is required for C# and Harmony templates.";

        if (request.Template == ModTemplateKind.Harmony && string.IsNullOrWhiteSpace(request.HarmonyRefVersion))
            return "Harmony reference version is required for the Harmony template.";

        if (File.Exists(modRoot))
            return $"Output path '{modRoot}' already exists as a file.";

        if (!request.Overwrite && Directory.Exists(modRoot) && Directory.EnumerateFileSystemEntries(modRoot).Any())
            return $"Output directory '{modRoot}' already exists and is not empty.";

        return null;
    }

    private static ModScaffoldResult Fail(string modRoot, ModScaffoldRequest request, string error) =>
        new(
            Ok: false,
            ModRoot: modRoot,
            PackageId: request.PackageId?.Trim() ?? string.Empty,
            Template: request.Template,
            CreatedFiles: [],
            GitInitialized: false,
            Warnings: [],
            Error: error);

    private static XDocument BuildAboutXml(ModScaffoldRequest request, string description)
    {
        var root = new XElement("ModMetaData",
            new XElement("packageId", request.PackageId.Trim()),
            new XElement("name", request.Name.Trim()),
            new XElement("author", request.Author.Trim()),
            new XElement("modVersion", "0.1.0"),
            new XElement("supportedVersions",
                new XElement("li", ScaffoldDefaults.RimWorldVersion)),
            new XElement("description", description));

        if (request.Template == ModTemplateKind.Harmony)
        {
            root.Add(
                new XElement("modDependencies",
                    new XElement("li",
                        new XElement("packageId", HarmonyPackageId),
                        new XElement("displayName", "Harmony"),
                        new XElement("steamWorkshopUrl", "steam://url/CommunityFilePage/2009463077"))),
                new XElement("loadAfter",
                    new XElement("li", HarmonyPackageId)));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
    }

    private static XDocument BuildLoadFoldersXml() =>
        new(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("loadFolders",
                new XElement(ScaffoldDefaults.RimWorldVersionFolder,
                    new XElement("li", "/"),
                    new XElement("li", ScaffoldDefaults.RimWorldVersion))));

    private static XDocument BuildExampleItemXml(string id) =>
        new(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("Defs",
                new XElement("ThingDef",
                    new XAttribute("ParentName", "ResourceBase"),
                    new XElement("defName", $"{id}_ExampleItem"),
                    new XElement("label", "example item"),
                    new XElement("description", "An example item generated by Subcore."),
                    new XElement("graphicData",
                        new XElement("texPath", "Things/Item/Resource/Steel"),
                        new XElement("graphicClass", "Graphic_StackCount")),
                    new XElement("statBases",
                        new XElement("MarketValue", "1"),
                        new XElement("Mass", "0.1"),
                        new XElement("MaxHitPoints", "50")),
                    new XElement("thingCategories",
                        new XElement("li", "Manufactured")))));

    private static XDocument BuildKeysXml(string id, string modName) =>
        new(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("LanguageData",
                new XElement($"{id}.Greeting", $"Hello from {modName}")));

    private static string BuildGitIgnore() =>
        """
        bin/
        obj/
        artifacts/
        .vs/
        Directory.Build.local.props
        *.user
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildReadme(string name, string description) =>
        $"""
        # {name}

        {description}

        ## License & Legal

        {LudeonEulaDisclaimer}
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildDocsIndex(string name, string description) =>
        $"""
        ---
        title: {YamlString(name)}
        description: {YamlString(description)}
        ---

        {description}

        ## Guides

        - [Getting Started](./guides/getting-started/)
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildDocsGettingStarted(string name, ModTemplateKind template)
    {
        var harmonyReq = template == ModTemplateKind.Harmony
            ? $"\n- Harmony (`{ScaffoldDefaults.HarmonyPackageId}`)"
            : string.Empty;

        return $"""
        ---
        title: Getting Started
        description: {YamlString($"How to install and use {name}.")}
        ---

        ## Requirements

        - RimWorld {ScaffoldDefaults.RimWorldVersion}{harmonyReq}

        ## Installation

        Subscribe on Steam Workshop or place the mod folder inside RimWorld's `Mods/` directory.
        """.Replace("\r\n", "\n") + "\n";
    }

    private static string BuildDirectoryBuildProps() =>
        """
        <Project>
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <LangVersion>latest</LangVersion>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
            <Version>0.1.0</Version>
            <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
          </PropertyGroup>

          <Import Project="Directory.Build.local.props" Condition="Exists('Directory.Build.local.props')" />
        </Project>
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildCsproj(ModScaffoldRequest request, string id)
    {
        var harmonyItems = request.Template == ModTemplateKind.Harmony
            ? $"""

                <ItemGroup Condition="'$(HarmonyDir)' == ''">
                  <PackageReference Include="Lib.Harmony.Ref" Version="{request.HarmonyRefVersion}" PrivateAssets="all" />
                </ItemGroup>

                <ItemGroup Condition="'$(HarmonyDir)' != ''">
                  <Reference Include="0Harmony" HintPath="$(HarmonyDir)/{ScaffoldDefaults.RimWorldVersion}/Assemblies/0Harmony.dll" Private="false" />
                </ItemGroup>
              """
            : string.Empty;

        return $"""
        <Project Sdk="Microsoft.NET.Sdk">

          <PropertyGroup>
            <AssemblyName>{id}</AssemblyName>
            <RootNamespace>{id}</RootNamespace>
            <OutputPath>../../{ScaffoldDefaults.RimWorldVersion}/Assemblies/</OutputPath>
            <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
            <GenerateDependencyFile>false</GenerateDependencyFile>
          </PropertyGroup>

          <ItemGroup Condition="'$(RimWorldDir)' == ''">
            <PackageReference Include="Krafs.Rimworld.Ref" Version="{request.RimWorldRefVersion}" ExcludeAssets="runtime" />
          </ItemGroup>

          <ItemGroup Condition="'$(RimWorldDir)' != ''">
            <Reference Include="Assembly-CSharp" HintPath="$(RimWorldDir)/Assembly-CSharp.dll" Private="false" />
            <Reference Include="UnityStubs" HintPath="$(RimWorldDir)/UnityStubs.dll" Private="false" />
            <Reference Include="Waylith" HintPath="$(RimWorldDir)/Waylith.dll" Private="false" />
          </ItemGroup>{harmonyItems}

        </Project>
        """.Replace("\r\n", "\n") + "\n";
    }

    private static string BuildModEntry(ModScaffoldRequest request, string id)
    {
        if (request.Template == ModTemplateKind.Harmony)
        {
            return $$"""
            using HarmonyLib;
            using Verse;

            namespace {{id}};

            public class ModEntry : Mod
            {
                public ModEntry(ModContentPack content) : base(content)
                {
                    new Harmony("{{request.PackageId.Trim()}}").PatchAll(typeof(ModEntry).Assembly);
                    Log.Message("[{{id}}] patched");
                }
            }
            """.Replace("\r\n", "\n") + "\n";
        }

        return $$"""
        using Verse;

        namespace {{id}};

        public class ModEntry : Mod
        {
            public ModEntry(ModContentPack content) : base(content)
            {
                Log.Message("[{{id}}] loaded");
            }
        }
        """.Replace("\r\n", "\n") + "\n";
    }

    private static string BuildFinalizeInitPatch(string id) =>
        $$"""
        using HarmonyLib;
        using Verse;

        namespace {{id}}.Patches;

        [HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
        public static class GameFinalizeInitPatch
        {
            public static void Postfix()
            {
                Log.Message("[{{id}}] Game.FinalizeInit postfix ran");
            }
        }
        """.Replace("\r\n", "\n") + "\n";

    private static void WriteXml(string modRoot, string relativePath, XDocument doc, List<string> createdFiles)
    {
        var fullPath = Path.Combine(modRoot, relativePath);
        var settings = new XmlWriterSettings
        {
            Encoding = AtomicFile.Utf8NoBom,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            OmitXmlDeclaration = false,
        };

        using var ms = new MemoryStream();
        using (var writer = XmlWriter.Create(ms, settings))
            doc.Save(writer);
        ms.WriteByte((byte)'\n');

        AtomicFile.WriteBytes(fullPath, ms.ToArray());
        createdFiles.Add(relativePath);
    }

    private static void WriteText(string modRoot, string relativePath, string content, List<string> createdFiles)
    {
        var fullPath = Path.Combine(modRoot, relativePath);
        AtomicFile.WriteText(fullPath, content);
        createdFiles.Add(relativePath);
    }

    private static bool TryInitGit(string modRoot, List<string> warnings)
    {
        try
        {
            using var process = ChildProcess.StartWithoutInput(new ProcessStartInfo("git", "init")
            {
                WorkingDirectory = modRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });

            if (process is null)
            {
                warnings.Add("Could not start git to initialize the repository.");
                return false;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                process.WaitForExit();
                warnings.Add("git init timed out after 30s.");
                return false;
            }

            _ = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0)
            {
                warnings.Add(string.IsNullOrEmpty(stderr)
                    ? $"git init exited with code {process.ExitCode}."
                    : $"git init failed: {stderr}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not run git init: {ex.Message}");
            return false;
        }
    }

    private static string ToPackageSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsAsciiLetterOrDigit(ch))
                builder.Append(char.ToLowerInvariant(ch));
        }

        return builder.Length > 0 ? builder.ToString() : fallback;
    }

    private static string ToKebabSlug(string name)
    {
        var builder = new StringBuilder(name.Length);
        var lastWasHyphen = true;

        foreach (var ch in name)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
                lastWasHyphen = false;
            }
            else if (!lastWasHyphen)
            {
                builder.Append('-');
                lastWasHyphen = true;
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length > 0 ? slug : "mod";
    }

    private static string YamlString(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ") + "\"";

    [GeneratedRegex(@"^[a-zA-Z0-9]+(\.[a-zA-Z0-9]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageIdRegex();
}
