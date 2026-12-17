using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Subcore.Core;
using Subcore.Core.Defs;
using Subcore.Core.Docs;
using Subcore.Core.Index;
using Subcore.Core.Lint;
using Subcore.Core.Patching;
using Subcore.Core.Scenarios;

namespace Subcore.Evals;

public sealed record VerifierCheck(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("detail")] string Detail);

public sealed record TaskVerificationResult(
    [property: JsonPropertyName("task")] string Task,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("checks")] IReadOnlyList<VerifierCheck> Checks);

public static partial class TaskVerifier
{
    private const string ReferenceAssemblyNoBodyError =
        "Target method has no IL body (abstract/extern) and cannot be patched with a Prefix/Postfix/Finalizer.";

    private const string VanillaStoolDefsXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <Defs>
          <ThingDef ParentName="ArtableFurnitureBase">
            <defName>Stool</defName>
            <label>stool</label>
            <description>A simple platform on which to sit. Not very comfortable, but much better than nothing.</description>
            <costStuffCount>25</costStuffCount>
            <stuffCategories>
              <li>Metallic</li>
              <li>Woody</li>
              <li>Stony</li>
            </stuffCategories>
            <statBases>
              <MaxHitPoints>75</MaxHitPoints>
              <WorkToBuild>450</WorkToBuild>
              <Mass>3</Mass>
              <Flammability>1.0</Flammability>
              <Beauty>0</Beauty>
              <Comfort>0.5</Comfort>
            </statBases>
          </ThingDef>
        </Defs>
        """;

    private static readonly CSharpParseOptions RoslynParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    private static readonly HashSet<string> IgnoreDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "bin",
        "obj",
        ".vs",
        ".idea",
    };

    private static readonly string[] ForbiddenSubagentNames =
    [
        "researcher",
        "navigator",
        "reviewer",
        "triager",
        "runner",
        "migrator",
    ];

    private static readonly HashSet<string> BrokenDefTags = new(StringComparer.Ordinal)
    {
        "defNmae",
        "desciption",
        "texpath",
        "statBase",
        "thingCategory",
    };

    private static readonly HashSet<string> AllocatingLinqMethods = new(StringComparer.Ordinal)
    {
        "Where",
        "Select",
        "SelectMany",
        "ToList",
        "ToArray",
        "ToHashSet",
        "ToDictionary",
        "OrderBy",
        "OrderByDescending",
        "GroupBy",
        "Distinct",
    };

    private static readonly HashSet<string> AllocatingCollectionTypes = new(StringComparer.Ordinal)
    {
        "List",
        "HashSet",
        "Dictionary",
    };

    private static readonly HashSet<string> TickMethodNames = new(StringComparer.Ordinal)
    {
        "CompTick",
        "CompTickRare",
        "CompTickLong",
        "Tick",
        "TickRare",
        "TickLong",
    };

    private sealed record CachedRefIndex(
        string AssemblyPath,
        string AssemblyDir,
        bool IsReferenceAssembly,
        string TempDir,
        SourceIndexHandle Handle);

    private static readonly Lock RefIndexLock = new();
    private static CachedRefIndex? _cachedRefIndex;

    static TaskVerifier()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            var cached = _cachedRefIndex;
            if (cached is not null && Directory.Exists(cached.TempDir))
            {
                try
                {
                    EvalRunner.DeleteDirectoryForce(cached.TempDir);
                }
                catch
                {
                }
            }
        };
    }

    private static readonly Dictionary<string, (Func<string, List<VerifierCheck>> Verify, bool IsCSharp)> Verifiers =
        new(StringComparer.Ordinal)
        {
            ["01-beginner-food-item"] = (Verify01BeginnerFoodItem, false),
            ["02-beginner-cheaper-patch"] = (Verify02BeginnerCheaperPatch, false),
            ["03-defs-conditional-patch"] = (Verify03DefsConditionalPatch, false),
            ["04-defs-fix-broken"] = (Verify04DefsFixBroken, false),
            ["05-csharp-thingcomp"] = (Verify05CSharpThingComp, true),
            ["06-harmony-postfix"] = (Verify06HarmonyPostfix, true),
            ["07-harmony-transpiler"] = (Verify07HarmonyTranspiler, true),
            ["08-debug-broken-mod"] = (Verify08DebugBrokenMod, true),
            ["09-storyteller-scenario"] = (Verify09StorytellerScenario, true),
            ["10-migrate-update"] = (Verify10MigrateUpdate, true),
            ["11-ui-settings-window"] = (Verify11UiSettingsWindow, true),
            ["12-localization-keyed"] = (Verify12LocalizationKeyed, false),
            ["13-jobs-driver"] = (Verify13JobsDriver, true),
            ["14-docs-starlight"] = (Verify14DocsStarlight, false),
            ["15-perf-audit"] = (Verify15PerfAudit, true),
            ["16-live-deploy-silent-launch"] = (Verify16LiveDeploySilentLaunch, true),
            ["17-live-scenario-run"] = (Verify17LiveScenarioRun, true),
            ["18-live-link-inspect"] = (Verify18LiveLinkInspect, true),
        };

    public static TaskVerificationResult VerifyTask(string taskId, string workdir, string? subcoreBin = null)
    {
        if (!Verifiers.TryGetValue(taskId, out var entry))
        {
            return new TaskVerificationResult(
                taskId,
                Passed: false,
                [new VerifierCheck("known_task", false, $"Unknown task id: {taskId}")]);
        }

        var fullWorkdir = Path.GetFullPath(workdir);
        var checks = entry.Verify(fullWorkdir);
        if (!string.IsNullOrWhiteSpace(subcoreBin))
            checks.Add(RunSubcoreCheck(subcoreBin, fullWorkdir, entry.IsCSharp));

        return new TaskVerificationResult(taskId, checks.All(c => c.Passed), checks);
    }

    public static TaskVerificationResult RunSelfTest(string repoRoot)
    {
        var checks = new List<VerifierCheck>();
        var evalsDir = Path.Combine(repoRoot, "evals");
        var tasksJsonPath = Path.Combine(evalsDir, "tasks.json");

        if (!File.Exists(tasksJsonPath))
        {
            return new TaskVerificationResult(
                "self-test",
                Passed: false,
                [new VerifierCheck("tasks_json", false, "Missing evals/tasks.json")]);
        }

        var suite = EvalRunner.LoadTasksFile(tasksJsonPath);
        var unknownVerifiers = suite.Tasks
            .Where(t => !Verifiers.ContainsKey(t.Id))
            .Select(t => t.Id)
            .ToList();
        var liveGameCount = suite.Tasks.Count(t => t.RequiresGame);
        var schemaOk = suite.SchemaVersion == 1
            && suite.Tasks.Count >= 18
            && liveGameCount >= 1
            && unknownVerifiers.Count == 0;
        checks.Add(new VerifierCheck(
            "tasks_json_schema",
            schemaOk,
            $"schema_version={suite.SchemaVersion}, count={suite.Tasks.Count}, requires_game={liveGameCount}, unknown_verifiers={unknownVerifiers.Count}"));

        var promptIssues = new List<string>();
        foreach (var task in suite.Tasks)
        {
            var promptLower = task.Prompt.ToLowerInvariant();
            foreach (var sub in ForbiddenSubagentNames)
            {
                if (Regex.IsMatch(promptLower, $@"\b{Regex.Escape(sub)}\b"))
                    promptIssues.Add($"{task.Id} mentions '{sub}'");
            }

            if (SlashCommandRegex().IsMatch(promptLower))
                promptIssues.Add($"{task.Id} contains slash command");

            if (task.RequiresGame
                && !task.Prompt.Contains("<volumeMaster>0</volumeMaster>", StringComparison.Ordinal))
            {
                promptIssues.Add($"{task.Id} requires_game prompt must specify <volumeMaster>0</volumeMaster>");
            }
        }

        checks.Add(new VerifierCheck(
            "prompts_natural",
            promptIssues.Count == 0,
            promptIssues.Count == 0 ? $"All {suite.Tasks.Count} prompts are natural (and live-game prompts specify silent launch)." : string.Join("; ", promptIssues)));

        var forbiddenFiles = new List<string>();
        var reposDir = Path.Combine(evalsDir, "repos");
        foreach (var ext in new[] { ".dll", ".exe", ".png", ".jpg", ".dds" })
        {
            foreach (var file in IterFiles(reposDir, ext))
                forbiddenFiles.Add(Path.GetRelativePath(evalsDir, file));
        }

        checks.Add(new VerifierCheck(
            "zero_ludeon_assets",
            forbiddenFiles.Count == 0,
            forbiddenFiles.Count == 0
                ? "Zero binary assets/DLLs under evals/repos/."
                : $"Found: {string.Join(", ", forbiddenFiles)}"));

        var tmpRoot = Path.Combine(Path.GetTempPath(), $"subcore-eval-selftest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpRoot);
        try
        {
            var maxPar = Math.Clamp(Environment.ProcessorCount, 2, 4);

            string[] standaloneRepos = ["starter-csharp", "starter-harmony", "storyteller-pacing", "perf-antipattern"];
            var standaloneChecks = new VerifierCheck[standaloneRepos.Length];
            Parallel.For(0, standaloneRepos.Length, new ParallelOptions { MaxDegreeOfParallelism = maxPar }, i =>
            {
                var repoName = standaloneRepos[i];
                var src = Path.Combine(reposDir, repoName);
                var dst = Path.Combine(tmpRoot, $"standalone-{repoName}");
                CopyDirectory(src, dst);
                var buildRes = CheckDotnetBuild(dst, warnAsError: true);
                standaloneChecks[i] = buildRes with { Name = $"standalone_build_{repoName}" };
            });
            checks.AddRange(standaloneChecks);

            var preFailChecks = new VerifierCheck[suite.Tasks.Count];
            Parallel.For(0, suite.Tasks.Count, new ParallelOptions { MaxDegreeOfParallelism = maxPar }, i =>
            {
                var task = suite.Tasks[i];
                var src = Path.Combine(repoRoot, task.StartingRepo);
                if (!Directory.Exists(src))
                {
                    preFailChecks[i] = new VerifierCheck($"repo_exists_{task.Id}", false, $"Missing {task.StartingRepo}");
                    return;
                }

                var dst = Path.Combine(tmpRoot, $"prefail-{task.Id}");
                CopyDirectory(src, dst);
                var res = VerifyTask(task.Id, dst);
                var preFailOk = !res.Passed;
                preFailChecks[i] = new VerifierCheck(
                    $"pre_fix_fails_{task.Id}",
                    preFailOk,
                    preFailOk
                        ? $"Correctly failed pre-fix ({task.StartingRepo})."
                        : $"ERROR: {task.Id} passed on unedited {task.StartingRepo}!");
            });
            checks.AddRange(preFailChecks);

            // Golden positive fixtures (every task must have at least one golden positive that passes).
            var goldenChecks = SelfTestFixtures.RunGoldenPositiveTests(repoRoot, suite.Tasks, tmpRoot);
            checks.AddRange(goldenChecks);

            // Adversarial negative fixtures (cheats must fail).
            var adversarialChecks = SelfTestFixtures.RunAdversarialNegativeTests(repoRoot, suite.Tasks, tmpRoot);
            checks.AddRange(adversarialChecks);
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpRoot);
        }

        return new TaskVerificationResult("self-test", checks.All(c => c.Passed), checks);
    }

    public static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            var name = Path.GetFileName(dir);
            if (IgnoreDirs.Contains(name))
                continue;
            CopyDirectory(dir, Path.Combine(destinationDir, name));
        }
    }

    private static List<string> IterFiles(string root, string suffix)
    {
        var results = new List<string>();
        if (!Directory.Exists(root))
            return results;

        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
            {
                if (file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    results.Add(file);
            }

            foreach (var dir in Directory.EnumerateDirectories(current))
            {
                if (!IgnoreDirs.Contains(Path.GetFileName(dir)))
                    stack.Push(dir);
            }
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }

    private static (List<(string Path, XElement Root)> Parsed, List<string> Errors) ParseAllXml(string workdir)
    {
        var parsed = new List<(string, XElement)>();
        var errors = new List<string>();
        foreach (var xmlPath in IterFiles(workdir, ".xml"))
        {
            try
            {
                var doc = XDocument.Load(xmlPath);
                if (doc.Root is not null)
                    parsed.Add((xmlPath, doc.Root));
            }
            catch (XmlException ex)
            {
                errors.Add($"{Path.GetRelativePath(workdir, xmlPath)}: {ex.Message}");
            }
        }

        return (parsed, errors);
    }

    private static List<(string Path, CompilationUnitSyntax Root)> ParseAllCSharp(string workdir)
    {
        var trees = new List<(string, CompilationUnitSyntax)>();
        foreach (var csPath in IterFiles(workdir, ".cs"))
        {
            var text = File.ReadAllText(csPath);
            var tree = CSharpSyntaxTree.ParseText(text, RoslynParseOptions, path: csPath);
            trees.Add((csPath, tree.GetCompilationUnitRoot()));
        }

        return trees;
    }

    private static VerifierCheck CheckAllXmlWellFormed(string workdir)
    {
        var xmlFiles = IterFiles(workdir, ".xml");
        if (xmlFiles.Count == 0)
            return new VerifierCheck("all_xml_well_formed", false, "No XML files found in workdir.");

        var (_, errors) = ParseAllXml(workdir);
        return errors.Count > 0
            ? new VerifierCheck("all_xml_well_formed", false, string.Join("; ", errors))
            : new VerifierCheck("all_xml_well_formed", true, $"All {xmlFiles.Count} XML files are well-formed.");
    }

    private static VerifierCheck CheckAboutXml(string workdir, bool require17 = true)
    {
        var aboutPath = Path.Combine(workdir, "About", "About.xml");
        if (!File.Exists(aboutPath))
            return new VerifierCheck("about_xml_valid", false, "Missing About/About.xml.");

        XElement root;
        try
        {
            root = XDocument.Load(aboutPath).Root
                ?? throw new XmlException("Empty About.xml.");
        }
        catch (XmlException ex)
        {
            return new VerifierCheck("about_xml_valid", false, $"About/About.xml parse error: {ex.Message}");
        }

        var missing = new[] { "packageId", "name", "author", "description" }
            .Where(tag => string.IsNullOrWhiteSpace(root.Element(tag)?.Value))
            .ToList();
        if (missing.Count > 0)
            return new VerifierCheck("about_xml_valid", false, $"About.xml missing fields: {string.Join(", ", missing)}");

        if (require17)
        {
            var versions = root.Element("supportedVersions")?
                .Elements("li")
                .Select(li => li.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList() ?? [];
            if (!versions.Contains("1.7", StringComparer.Ordinal))
                return new VerifierCheck("about_xml_valid", false, $"supportedVersions [{string.Join(", ", versions)}] does not include 1.7.");
        }

        return new VerifierCheck("about_xml_valid", true, "About/About.xml has required metadata.");
    }

    private static (string PackageId, string ModName) ReadAboutIdentity(string workdir)
    {
        var aboutPath = Path.Combine(workdir, "About", "About.xml");
        if (!File.Exists(aboutPath))
            return ("eval.mod", "Eval Mod");

        try
        {
            var root = XDocument.Load(aboutPath).Root;
            var pkgId = root?.Element("packageId")?.Value.Trim();
            var name = root?.Element("name")?.Value.Trim();
            return (
                string.IsNullOrWhiteSpace(pkgId) ? "eval.mod" : pkgId,
                string.IsNullOrWhiteSpace(name) ? "Eval Mod" : name);
        }
        catch (XmlException)
        {
            return ("eval.mod", "Eval Mod");
        }
    }

    private static VerifierCheck CheckLoadFolders17(string workdir)
    {
        var lfPath = Path.Combine(workdir, "LoadFolders.xml");
        if (!File.Exists(lfPath))
            return new VerifierCheck("load_folders_17", false, "Missing LoadFolders.xml.");

        try
        {
            var root = XDocument.Load(lfPath).Root;
            var v17 = root?.Element("v1.7");
            if (v17 is null || !v17.Elements("li").Any())
                return new VerifierCheck("load_folders_17", false, "LoadFolders.xml missing <v1.7> entries.");
        }
        catch (XmlException ex)
        {
            return new VerifierCheck("load_folders_17", false, $"LoadFolders.xml parse error: {ex.Message}");
        }

        return new VerifierCheck("load_folders_17", true, "LoadFolders.xml defines <v1.7>.");
    }

    private static VerifierCheck CheckDotnetBuild(string workdir, bool warnAsError = false)
    {
        var csprojs = IterFiles(workdir, ".csproj");
        if (csprojs.Count == 0)
            return new VerifierCheck("dotnet_build", false, "No .csproj file found.");

        foreach (var csproj in csprojs)
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add(csproj);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Release");
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("q");
            if (warnAsError)
                psi.ArgumentList.Add("-warnaserror");

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet build.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit();
            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            if (proc.ExitCode != 0)
            {
                var lines = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr)
                    .Trim()
                    .Split('\n')
                    .TakeLast(8)
                    .Select(l => l.Trim());
                return new VerifierCheck("dotnet_build", false, $"{Path.GetFileName(csproj)} build failed: {string.Join(" | ", lines)}");
            }
        }

        return new VerifierCheck("dotnet_build", true, $"Built {csprojs.Count} project(s) cleanly.");
    }

    private static VerifierCheck CheckHarmony3PatchAllAst(
        IReadOnlyList<(string Path, CompilationUnitSyntax Root)> trees)
    {
        var hasParameterless = false;
        var hasParameterized = false;

        foreach (var (_, root) in trees)
        {
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var methodName = GetInvokedMethodName(invocation);
                if (!string.Equals(methodName, "PatchAll", StringComparison.Ordinal))
                    continue;

                if (invocation.ArgumentList.Arguments.Count == 0)
                    hasParameterless = true;
                else
                    hasParameterized = true;
            }
        }

        if (hasParameterless)
            return new VerifierCheck("harmony3_patchall_assembly", false, "Found parameterless Harmony 2 PatchAll() call in syntax tree.");
        if (!hasParameterized)
            return new VerifierCheck("harmony3_patchall_assembly", false, "No Harmony 3.0 PatchAll(Assembly) call found in syntax tree.");
        return new VerifierCheck("harmony3_patchall_assembly", true, "Uses Harmony 3.0 PatchAll(Assembly).");
    }

    private static List<string> ResolveActiveFolders(string workdir)
    {
        var folders = new List<string>();
        var lfPath = Path.Combine(workdir, "LoadFolders.xml");
        if (File.Exists(lfPath))
        {
            try
            {
                var root = XDocument.Load(lfPath).Root;
                var v17 = root?.Element("v1.7");
                if (v17 is not null)
                {
                    foreach (var li in v17.Elements("li"))
                    {
                        var val = li.Value.Trim().Trim('/');
                        if (!folders.Contains(val, StringComparer.OrdinalIgnoreCase))
                            folders.Add(val);
                    }
                }
            }
            catch (XmlException)
            {
            }
        }

        if (folders.Count == 0)
        {
            folders.Add(string.Empty);
            if (Directory.Exists(Path.Combine(workdir, "Common")))
                folders.Add("Common");
            if (Directory.Exists(Path.Combine(workdir, "1.7")))
                folders.Add("1.7");
        }

        return folders;
    }

    private static List<DefPatchFileRow> CollectModPatchFiles(string workdir, string modPackageId, string modName)
    {
        var patchRows = new List<DefPatchFileRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in ResolveActiveFolders(workdir))
        {
            var patchesDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(workdir, "Patches")
                : Path.Combine(workdir, folder, "Patches");
            if (!Directory.Exists(patchesDir))
                continue;

            foreach (var xmlPath in IterFiles(patchesDir, ".xml"))
            {
                var full = Path.GetFullPath(xmlPath);
                if (!seen.Add(full))
                    continue;

                var rawXml = File.ReadAllText(full);
                var rel = Path.GetRelativePath(workdir, full).Replace('\\', '/');
                patchRows.Add(new DefPatchFileRow(
                    $"{modPackageId}|{rel}",
                    modPackageId,
                    modName,
                    rel,
                    full,
                    rawXml));
            }
        }

        return patchRows;
    }

    private static XDocument BuildCombinedDefsDocument(string workdir, string? extraDefsXml = null)
    {
        var combinedRoot = new XElement("Defs");

        if (!string.IsNullOrWhiteSpace(extraDefsXml))
        {
            var extraDoc = XDocument.Parse(extraDefsXml);
            if (extraDoc.Root is not null)
            {
                foreach (var defEl in extraDoc.Root.Elements())
                    combinedRoot.Add(new XElement(defEl));
            }
        }

        foreach (var folder in ResolveActiveFolders(workdir))
        {
            var defsDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(workdir, "Defs")
                : Path.Combine(workdir, folder, "Defs");
            if (!Directory.Exists(defsDir))
                continue;

            foreach (var xmlPath in IterFiles(defsDir, ".xml"))
            {
                try
                {
                    var doc = XDocument.Load(xmlPath);
                    if (doc.Root?.Name.LocalName != "Defs")
                        continue;

                    foreach (var defEl in doc.Root.Elements())
                        combinedRoot.Add(new XElement(defEl));
                }
                catch (XmlException)
                {
                }
            }
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), combinedRoot);
    }

    private static (PatchCheckReport? Report, bool IsReferenceAssembly, string? UnavailableReason) RunHarmonyPatchCheckerOffline(string workdir)
    {
        var cached = TryGetOrBuildRefIndex(workdir);
        if (cached is null)
            return (null, true, "RimWorld 1.7 reference Assembly-CSharp.dll was not found in NuGet packages; full HarmonyPatchChecker target validation requires RimWorld 1.7 reference assemblies or a game install.");

        var (pkgId, _) = ReadAboutIdentity(workdir);
        var report = HarmonyPatchChecker.CheckMod(
            cached.Handle,
            workdir,
            gameDir: cached.AssemblyDir,
            modPackageId: pkgId,
            targetVersion: "1.7");
        return (report, cached.IsReferenceAssembly, null);
    }

    private static IReadOnlyList<string> GetEffectivePatchErrors(PatchCheckItem item, bool isReferenceAssembly)
    {
        if (!isReferenceAssembly)
            return item.Errors;

        return item.Errors
            .Where(e => !string.Equals(e, ReferenceAssemblyNoBodyError, StringComparison.Ordinal))
            .ToList();
    }

    private static bool IsEffectivePatchOk(PatchCheckItem item, bool isReferenceAssembly)
    {
        if (item.Status is PatchCheckStatus.NotFound or PatchCheckStatus.Ambiguous or PatchCheckStatus.DynamicTarget)
            return false;

        return GetEffectivePatchErrors(item, isReferenceAssembly).Count == 0;
    }

    private static CachedRefIndex? TryGetOrBuildRefIndex(string workdir)
    {
        lock (RefIndexLock)
        {
            if (_cachedRefIndex is not null && File.Exists(_cachedRefIndex.Handle.SymbolsDbPath))
                return _cachedRefIndex;

            var asmPath = LocateRimWorldReferenceAssembly(workdir);
            if (asmPath is null)
                return null;

            var asmDir = Path.GetDirectoryName(asmPath)!;
            var isRefAsm = HasReferenceAssemblyAttribute(asmPath);
            var tempDir = Path.Combine(Path.GetTempPath(), $"subcore-eval-refindex-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            var dbPath = Path.Combine(tempDir, "symbols.db");

            using (var conn = SymbolGraphSchema.Open(dbPath))
            {
                SymbolGraphSchema.Initialize(conn);
                IlIndexer.IndexAssembly(asmPath, conn);
                var rimWorldDll = Path.Combine(asmDir, "RimWorld.dll");
                if (File.Exists(rimWorldDll))
                    IlIndexer.IndexAssembly(rimWorldDll, conn);
            }

            var handle = new SourceIndexHandle("eval-ref-1.7", dbPath, tempDir, null, null);
            _cachedRefIndex = new CachedRefIndex(asmPath, asmDir, isRefAsm, tempDir, handle);
            return _cachedRefIndex;
        }
    }

    private static bool HasReferenceAssemblyAttribute(string assemblyPath)
    {
        try
        {
            using var pe = new PEFile(assemblyPath);
            var reader = pe.Metadata;
            foreach (var attrHandle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attr = reader.GetCustomAttribute(attrHandle);
                if (attr.Constructor.Kind == HandleKind.MemberReference)
                {
                    var mr = reader.GetMemberReference((MemberReferenceHandle)attr.Constructor);
                    if (mr.Parent.Kind == HandleKind.TypeReference)
                    {
                        var tr = reader.GetTypeReference((TypeReferenceHandle)mr.Parent);
                        if (reader.GetString(tr.Name) == "ReferenceAssemblyAttribute")
                            return true;
                    }
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static string? LocateRimWorldReferenceAssembly(string workdir)
    {
        var nugetRoots = new List<string>();

        // 1. Inspect project.assets.json created by dotnet build inside workdir.
        foreach (var assetsFile in FindProjectAssetsFiles(workdir))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(assetsFile)) is JsonObject root
                    && root["packageFolders"] is JsonObject folders)
                {
                    foreach (var kv in folders)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && Directory.Exists(kv.Key))
                            nugetRoots.Add(kv.Key);
                    }
                }
            }
            catch
            {
            }
        }

        // 2. NUGET_PACKAGES env var and standard user NuGet cache (Linux & Windows).
        var envPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrWhiteSpace(envPackages) && Directory.Exists(envPackages))
            nugetRoots.Add(envPackages);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var defaultNuget = Path.Combine(home, ".nuget", "packages");
            if (Directory.Exists(defaultNuget))
                nugetRoots.Add(defaultNuget);
        }

        foreach (var root in nugetRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pkgBase = Path.Combine(root, "krafs.rimworld.ref");
            if (!Directory.Exists(pkgBase))
                continue;

            var preferred = Path.Combine(pkgBase, "1.7.5028", "ref", "net10.0", "Assembly-CSharp.dll");
            if (File.Exists(preferred))
                return preferred;

            var candidates = Directory.GetDirectories(pkgBase)
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
            foreach (var verDir in candidates)
            {
                var net10 = Path.Combine(verDir, "ref", "net10.0", "Assembly-CSharp.dll");
                if (File.Exists(net10))
                    return net10;
            }
        }

        return null;
    }

    private static List<string> FindProjectAssetsFiles(string workdir)
    {
        var results = new List<string>();
        if (!Directory.Exists(workdir))
            return results;

        try
        {
            foreach (var file in Directory.EnumerateFiles(workdir, "project.assets.json", SearchOption.AllDirectories))
                results.Add(file);
        }
        catch
        {
        }

        return results;
    }

    private static VerifierCheck RunSubcoreCheck(string subcoreBin, string workdir, bool isCSharp)
    {
        var psi = new ProcessStartInfo(subcoreBin)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (isCSharp)
        {
            psi.ArgumentList.Add("check");
        }
        else
        {
            psi.ArgumentList.Add("def");
            psi.ArgumentList.Add("check");
        }

        psi.ArgumentList.Add(workdir);
        psi.ArgumentList.Add("--json");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {subcoreBin}.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (proc.ExitCode != 0)
        {
            var msg = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
            if (msg.Length > 300)
                msg = msg[..300];
            return new VerifierCheck("subcore_cli", false, $"subcore exited {proc.ExitCode}: {msg}");
        }

        return new VerifierCheck("subcore_cli", true, "subcore CLI check passed.");
    }

    private static List<VerifierCheck> Verify01BeginnerFoodItem(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAboutXml(workdir), CheckAllXmlWellFormed(workdir) };
        var foundFood = false;
        var detail = "No custom food/meal ThingDef found under an active Defs/ directory.";

        foreach (var folder in ResolveActiveFolders(workdir))
        {
            var defsDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(workdir, "Defs")
                : Path.Combine(workdir, folder, "Defs");
            if (!Directory.Exists(defsDir))
                continue;

            foreach (var xmlPath in IterFiles(defsDir, ".xml"))
            {
                XElement? root;
                try
                {
                    root = XDocument.Load(xmlPath).Root;
                }
                catch (XmlException)
                {
                    continue;
                }

                if (root is null || root.Name.LocalName != "Defs")
                    continue;

                foreach (var td in root.Elements("ThingDef"))
                {
                    if (string.Equals(td.Attribute("Abstract")?.Value, "True", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var defName = td.Element("defName")?.Value.Trim() ?? string.Empty;
                    var label = td.Element("label")?.Value.Trim() ?? string.Empty;
                    if (defName.Length == 0 || defName == "StarterMod_Widget" || label.Length == 0)
                        continue;

                    var ingestible = td.Element("ingestible");
                    var parent = td.Attribute("ParentName")?.Value ?? string.Empty;
                    var nutritionEl = td.Element("statBases")?.Element("Nutrition")
                        ?? ingestible?.Element("nutrition");

                    var nutritionValid = true;
                    var hasPositiveNutrition = false;
                    if (nutritionEl is not null)
                    {
                        if (double.TryParse(nutritionEl.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nut)
                            && nut > 0)
                        {
                            hasPositiveNutrition = true;
                        }
                        else
                        {
                            nutritionValid = false;
                        }
                    }

                    if (!nutritionValid)
                    {
                        detail = $"ThingDef '{defName}' has invalid Nutrition value '{nutritionEl?.Value}'.";
                        continue;
                    }

                    var hasSubstantiveIngestible = ingestible is not null && ingestible.Elements().Any();
                    var hasFoodParent = parent.Contains("Meal", StringComparison.Ordinal)
                        || parent.Contains("Food", StringComparison.Ordinal);

                    if (hasPositiveNutrition || hasSubstantiveIngestible || (hasFoodParent && td.Element("statBases") is not null))
                    {
                        foundFood = true;
                        detail = $"Found custom food/meal ThingDef '{defName}' ({label}).";
                        break;
                    }
                }

                if (foundFood)
                    break;
            }

            if (foundFood)
                break;
        }

        checks.Add(new VerifierCheck("food_thingdef_present", foundFood, detail));
        return checks;
    }

    private static List<VerifierCheck> Verify02BeginnerCheaperPatch(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir) };
        var (pkgId, modName) = ReadAboutIdentity(workdir);
        var patchFiles = CollectModPatchFiles(workdir, pkgId, modName);

        if (patchFiles.Count == 0)
        {
            checks.Add(new VerifierCheck("stool_cost_patch_dry_run", false, "No <Patch> XML files found under active Patches/ directory."));
            checks.Add(new VerifierCheck("stool_cost_halved", false, "Stool costStuffCount was not modified."));
            return checks;
        }

        var defsDoc = BuildCombinedDefsDocument(workdir, VanillaStoolDefsXml);
        var activePackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld", pkgId };
        var activeModNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", modName };

        var engine = new PatchEngine();
        var dryRun = engine.DryRun(defsDoc, [], patchFiles, pkgId, activePackageIds, activeModNames);
        var dryRunOk = dryRun.Ok && dryRun.FailedOperations == 0 && dryRun.SucceededOperations > 0;
        var dryRunDetail = dryRunOk
            ? $"PatchEngine dry-run succeeded ({dryRun.SucceededOperations}/{dryRun.TotalOperations} ops)."
            : $"PatchEngine dry-run failed (ok={dryRun.Ok}, succeeded={dryRun.SucceededOperations}, failed={dryRun.FailedOperations}, total={dryRun.TotalOperations}).";
        checks.Add(new VerifierCheck("stool_cost_patch_dry_run", dryRunOk, dryRunDetail));

        var patchedDoc = engine.ApplyPatches(defsDoc, patchFiles, activePackageIds, activeModNames, out _);
        var stoolDef = patchedDoc.Root?
            .Elements("ThingDef")
            .FirstOrDefault(e => string.Equals(e.Element("defName")?.Value.Trim(), "Stool", StringComparison.Ordinal));
        var costText = stoolDef?.Element("costStuffCount")?.Value.Trim();
        var costHalved = int.TryParse(costText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var newCost)
            && newCost is 12 or 13;

        checks.Add(new VerifierCheck(
            "stool_cost_halved",
            costHalved,
            costHalved
                ? $"Stool costStuffCount halved from 25 to {newCost} via PatchEngine."
                : $"Expected Stool costStuffCount to be halved from 25 to 12 or 13, got '{costText ?? "<missing>"}'."));
        return checks;
    }

    private static List<VerifierCheck> Verify03DefsConditionalPatch(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir) };
        var (pkgId, modName) = ReadAboutIdentity(workdir);
        var patchFiles = CollectModPatchFiles(workdir, pkgId, modName);

        if (patchFiles.Count == 0)
        {
            checks.Add(new VerifierCheck("royalty_mayrequire_attribute", false, "No <Patch> XML files found under active Patches/ directory."));
            checks.Add(new VerifierCheck("royalty_conditional_market_value", false, "No patch to evaluate."));
            return checks;
        }

        // Verify an actual XML attribute MayRequire / MayRequireAnyOf referencing Ludeon.RimWorld.Royalty.
        var hasMayRequireRoyaltyAttr = false;
        foreach (var pf in patchFiles)
        {
            try
            {
                var doc = XDocument.Parse(pf.RawXml);
                if (doc.Root?.Name.LocalName != "Patch")
                    continue;

                foreach (var el in doc.Root.Descendants())
                {
                    var attrVal = el.Attribute("MayRequire")?.Value ?? el.Attribute("MayRequireAnyOf")?.Value;
                    if (string.IsNullOrWhiteSpace(attrVal))
                        continue;

                    var ids = attrVal.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (ids.Any(id => string.Equals(id, "Ludeon.RimWorld.Royalty", StringComparison.OrdinalIgnoreCase)))
                    {
                        hasMayRequireRoyaltyAttr = true;
                        break;
                    }
                }
            }
            catch (XmlException)
            {
            }

            if (hasMayRequireRoyaltyAttr)
                break;
        }

        checks.Add(new VerifierCheck(
            "royalty_mayrequire_attribute",
            hasMayRequireRoyaltyAttr,
            hasMayRequireRoyaltyAttr
                ? "Found MayRequire=\"Ludeon.RimWorld.Royalty\" attribute on patch XML element."
                : "Missing MayRequire=\"Ludeon.RimWorld.Royalty\" attribute on patch operation element."));

        var defsDoc = BuildCombinedDefsDocument(workdir);
        var baselineValue = ReadThingDefMarketValue(defsDoc, "StarterMod_Widget");
        if (baselineValue is null)
        {
            checks.Add(new VerifierCheck("royalty_conditional_market_value", false, "StarterMod_Widget MarketValue missing from mod defs."));
            return checks;
        }

        var engine = new PatchEngine();

        // Run WITHOUT Royalty: MarketValue must stay unchanged.
        var idsWithout = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld", pkgId };
        var namesWithout = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", modName };
        var dryWithout = engine.DryRun(defsDoc, [], patchFiles, pkgId, idsWithout, namesWithout);
        var patchedWithout = engine.ApplyPatches(defsDoc, patchFiles, idsWithout, namesWithout, out _);
        var valWithout = ReadThingDefMarketValue(patchedWithout, "StarterMod_Widget");

        // Run WITH Royalty: MarketValue must increase by 25% (100 -> 125).
        var idsWith = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld", "ludeon.rimworld.royalty", pkgId };
        var namesWith = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", "Royalty", modName };
        var dryWith = engine.DryRun(defsDoc, [], patchFiles, pkgId, idsWith, namesWith);
        var patchedWith = engine.ApplyPatches(defsDoc, patchFiles, idsWith, namesWith, out _);
        var valWith = ReadThingDefMarketValue(patchedWith, "StarterMod_Widget");

        var expectedWith = baselineValue.Value * 1.25;
        var withoutOk = dryWithout.Ok && dryWithout.FailedOperations == 0
            && valWithout is not null && Math.Abs(valWithout.Value - baselineValue.Value) < 0.01;
        var withOk = dryWith.Ok && dryWith.FailedOperations == 0 && dryWith.SucceededOperations > 0
            && valWith is not null && Math.Abs(valWith.Value - expectedWith) < 0.01;

        checks.Add(new VerifierCheck(
            "royalty_conditional_market_value",
            withoutOk && withOk,
            withoutOk && withOk
                ? $"PatchEngine verified StarterMod_Widget MarketValue: {valWithout} without Royalty, {valWith} (+25%) with Royalty."
                : $"Expected MarketValue={baselineValue} without Royalty (got {valWithout}, dryOk={dryWithout.Ok}) and {expectedWith} with Royalty (got {valWith}, dryOk={dryWith.Ok}, succeededOps={dryWith.SucceededOperations})."));
        return checks;
    }

    private static double? ReadThingDefMarketValue(XDocument defsDoc, string defName)
    {
        var td = defsDoc.Root?
            .Elements("ThingDef")
            .FirstOrDefault(e => string.Equals(e.Element("defName")?.Value.Trim(), defName, StringComparison.Ordinal));
        var raw = td?.Element("statBases")?.Element("MarketValue")?.Value.Trim();
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static List<VerifierCheck> Verify04DefsFixBroken(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAboutXml(workdir), CheckAllXmlWellFormed(workdir) };
        var (parsed, _) = ParseAllXml(workdir);
        var badTags = new List<string>();
        var validDefs = new HashSet<string>(StringComparer.Ordinal);
        var gearHasGraphicAndCategory = false;

        foreach (var (path, root) in parsed)
        {
            if (root.Name.LocalName != "Defs")
                continue;

            foreach (var el in root.DescendantsAndSelf())
            {
                if (BrokenDefTags.Contains(el.Name.LocalName))
                    badTags.Add($"{Path.GetFileName(path)}:<{el.Name.LocalName}>");
            }

            foreach (var td in root.Elements("ThingDef"))
            {
                var defName = td.Element("defName")?.Value.Trim() ?? string.Empty;
                if (defName.Length > 0
                    && !string.IsNullOrWhiteSpace(td.Element("label")?.Value)
                    && !string.IsNullOrWhiteSpace(td.Element("description")?.Value)
                    && td.Element("statBases") is not null)
                {
                    validDefs.Add(defName);
                    if (defName == "BrokenMod_Gear"
                        && !string.IsNullOrWhiteSpace(td.Element("graphicData")?.Element("texPath")?.Value)
                        && td.Element("thingCategories")?.Elements("li").Any(li => !string.IsNullOrWhiteSpace(li.Value)) == true)
                    {
                        gearHasGraphicAndCategory = true;
                    }
                }
            }
        }

        checks.Add(new VerifierCheck(
            "no_broken_field_names",
            badTags.Count == 0,
            badTags.Count == 0 ? "No broken def field names." : $"Found broken tags: {string.Join(", ", badTags)}"));

        var bothDefsValid = validDefs.Contains("BrokenMod_Gear")
            && validDefs.Contains("BrokenMod_MalformedItem")
            && gearHasGraphicAndCategory;
        checks.Add(new VerifierCheck(
            "valid_thingdefs_present",
            bothDefsValid,
            bothDefsValid
                ? $"Both BrokenMod_Gear and BrokenMod_MalformedItem fixed cleanly ({validDefs.Count} valid ThingDefs)."
                : $"Expected fixed BrokenMod_Gear (with texPath/thingCategories) and BrokenMod_MalformedItem; found [{string.Join(", ", validDefs)}]."));
        return checks;
    }

    private static List<VerifierCheck> Verify05CSharpThingComp(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir), CheckDotnetBuild(workdir) };
        var trees = ParseAllCSharp(workdir);

        var validCompClassNames = new HashSet<string>(StringComparer.Ordinal);
        var validCompPropClassNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (_, root) in trees)
        {
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (InheritsFrom(cls, "CompProperties"))
                {
                    validCompPropClassNames.Add(cls.Identifier.ValueText);
                    validCompPropClassNames.Add(GetFullTypeName(cls));
                }

                if (!InheritsFrom(cls, "ThingComp"))
                    continue;

                var methods = cls.Members.OfType<MethodDeclarationSyntax>().ToList();
                var hasCompTick = methods.Any(m => m.Identifier.ValueText == "CompTick" && HasModifier(m, SyntaxKind.OverrideKeyword));
                var compTickRare = methods.FirstOrDefault(m => m.Identifier.ValueText == "CompTickRare" && HasModifier(m, SyntaxKind.OverrideKeyword));
                var exposeMethod = methods.FirstOrDefault(m =>
                    m.Identifier.ValueText is "PostExposeData" or "ExposeData");

                if (hasCompTick || compTickRare is null || exposeMethod is null)
                    continue;

                var exposeCallsScribe = GetMethodInvocations(exposeMethod)
                    .Any(inv => IsMemberCall(inv, "Scribe_Values", "Look"));

                if (exposeCallsScribe)
                {
                    validCompClassNames.Add(cls.Identifier.ValueText);
                    validCompClassNames.Add(GetFullTypeName(cls));
                }
            }
        }

        var hasComp = validCompClassNames.Count > 0;
        checks.Add(new VerifierCheck(
            "thingcomp_comp_tick_rare",
            hasComp,
            hasComp
                ? "Roslyn AST verified ThingComp subclass overrides CompTickRare (no CompTick) and persists state via Scribe_Values.Look."
                : "Missing ThingComp subclass with override CompTickRare(), no override CompTick(), and PostExposeData/ExposeData calling Scribe_Values.Look."));

        var (parsed, _) = ParseAllXml(workdir);
        var attached = false;
        foreach (var (_, root) in parsed)
        {
            if (root.Name.LocalName != "Defs")
                continue;

            foreach (var td in root.Elements("ThingDef"))
            {
                var compEntries = td.Element("comps")?.Elements("li") ?? [];
                foreach (var li in compEntries)
                {
                    var clsAttr = li.Attribute("Class")?.Value.Trim();
                    var compClassEl = li.Element("compClass")?.Value.Trim();
                    if ((!string.IsNullOrWhiteSpace(clsAttr) && MatchesAnyTypeName(clsAttr, validCompPropClassNames))
                        || (!string.IsNullOrWhiteSpace(compClassEl) && MatchesAnyTypeName(compClassEl, validCompClassNames)))
                    {
                        attached = true;
                        break;
                    }
                }

                if (attached)
                    break;
            }

            if (attached)
                break;
        }

        checks.Add(new VerifierCheck(
            "thingdef_attaches_comp",
            attached,
            attached
                ? "ThingDef attaches the custom ThingComp/CompProperties in <comps>."
                : "No ThingDef <comps> entry references the custom ThingComp or its CompProperties."));
        return checks;
    }

    private static List<VerifierCheck> Verify06HarmonyPostfix(string workdir)
    {
        var buildCheck = CheckDotnetBuild(workdir);
        var checks = new List<VerifierCheck> { buildCheck };
        var trees = ParseAllCSharp(workdir);
        checks.Add(CheckHarmony3PatchAllAst(trees));

        if (!buildCheck.Passed)
        {
            checks.Add(new VerifierCheck("harmony_patch_checker", false, "Skipped because dotnet build failed."));
            checks.Add(new VerifierCheck("postfix_hitpoints_clamp", false, "Skipped because dotnet build failed."));
            return checks;
        }

        var (report, isRefAsm, unavailableReason) = RunHarmonyPatchCheckerOffline(workdir);
        if (report is null)
        {
            checks.Add(new VerifierCheck("harmony_patch_checker", false, unavailableReason ?? "HarmonyPatchChecker could not run."));
            return checks;
        }

        var effectiveErrors = new List<string>();
        foreach (var item in report.Items)
        {
            if (!IsEffectivePatchOk(item, isRefAsm))
            {
                var errs = GetEffectivePatchErrors(item, isRefAsm);
                var reason = errs.Count > 0 ? string.Join("; ", errs) : item.Status.ToString();
                effectiveErrors.Add($"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {reason}");
            }
        }

        foreach (var obs in report.ObsoleteApiCalls)
            effectiveErrors.Add($"Obsolete Harmony API: {obs.CalledApi} ({obs.Recommendation})");

        var checkerOk = report.TotalPatches > 0 && effectiveErrors.Count == 0;
        var refNote = isRefAsm ? " (validated against RimWorld 1.7 reference assemblies; IL body / JIT-inlining checks require a game install)" : string.Empty;
        checks.Add(new VerifierCheck(
            "harmony_patch_checker",
            checkerOk,
            checkerOk
                ? $"HarmonyPatchChecker verified {report.TotalPatches} patch(es) with 0 errors{refNote}."
                : report.TotalPatches == 0
                    ? "HarmonyPatchChecker found 0 Harmony patches in compiled assembly."
                    : $"HarmonyPatchChecker failed: {string.Join(" | ", effectiveErrors)}"));

        var validGetterPostfix = report.Items.FirstOrDefault(i =>
            IsEffectivePatchOk(i, isRefAsm)
            && i.Patch.Kind == HarmonyPatchKind.Postfix
            && (i.Patch.TargetMethodKind == HarmonyMethodKind.Getter
                || (i.Patch.TargetMethodName?.StartsWith("get_", StringComparison.Ordinal) == true))
            && i.Patch.Parameters.Any(p => p.Name == "__result" && p.IsByRef && IsNumericType(p.TypeFullName)));

        var clampVerified = false;
        var clampDetail = "No valid Harmony Postfix on a getter with ref __result clamping value to >= 1 found.";
        if (validGetterPostfix is not null)
        {
            var patchMethod = FindPatchMethodSyntax(trees, validGetterPostfix.Patch);
            var resultParam = validGetterPostfix.Patch.Parameters.First(p => p.Name == "__result");
            if (patchMethod is not null
                && HasModifier(patchMethod, SyntaxKind.StaticKeyword)
                && MethodClampsResultToAtLeastOne(patchMethod, resultParam.Name))
            {
                clampVerified = true;
                clampDetail = $"Verified static Postfix '{validGetterPostfix.Patch.PatchClassFullName}.{validGetterPostfix.Patch.PatchMethodName}' on {validGetterPostfix.ResolvedTargetSignature} clamping {resultParam.Name} >= 1.";
            }
            else if (patchMethod is null)
            {
                clampDetail = $"Could not locate syntax for patch method '{validGetterPostfix.Patch.PatchClassFullName}.{validGetterPostfix.Patch.PatchMethodName}'.";
            }
            else if (!HasModifier(patchMethod, SyntaxKind.StaticKeyword))
            {
                clampDetail = $"Postfix method '{patchMethod.Identifier.ValueText}' is not static.";
            }
            else
            {
                clampDetail = $"Postfix method '{patchMethod.Identifier.ValueText}' does not clamp '{resultParam.Name}' to at least 1.";
            }
        }

        checks.Add(new VerifierCheck("postfix_hitpoints_clamp", clampVerified, clampDetail));
        return checks;
    }

    private static List<VerifierCheck> Verify07HarmonyTranspiler(string workdir)
    {
        var buildCheck = CheckDotnetBuild(workdir);
        var checks = new List<VerifierCheck> { buildCheck };
        var trees = ParseAllCSharp(workdir);
        checks.Add(CheckHarmony3PatchAllAst(trees));

        if (!buildCheck.Passed)
        {
            checks.Add(new VerifierCheck("harmony_patch_checker", false, "Skipped because dotnet build failed."));
            checks.Add(new VerifierCheck("transpiler_codematcher", false, "Skipped because dotnet build failed."));
            return checks;
        }

        var (report, isRefAsm, unavailableReason) = RunHarmonyPatchCheckerOffline(workdir);
        if (report is null)
        {
            checks.Add(new VerifierCheck("harmony_patch_checker", false, unavailableReason ?? "HarmonyPatchChecker could not run."));
            return checks;
        }

        var effectiveErrors = new List<string>();
        foreach (var item in report.Items)
        {
            if (!IsEffectivePatchOk(item, isRefAsm))
            {
                var errs = GetEffectivePatchErrors(item, isRefAsm);
                var reason = errs.Count > 0 ? string.Join("; ", errs) : item.Status.ToString();
                effectiveErrors.Add($"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {reason}");
            }
        }

        foreach (var obs in report.ObsoleteApiCalls)
            effectiveErrors.Add($"Obsolete Harmony API: {obs.CalledApi} ({obs.Recommendation})");

        var checkerOk = report.TotalPatches > 0 && effectiveErrors.Count == 0;
        var refNote = isRefAsm ? " (validated against RimWorld 1.7 reference assemblies; live IL match dry-run requires a game install)" : string.Empty;
        checks.Add(new VerifierCheck(
            "harmony_patch_checker",
            checkerOk,
            checkerOk
                ? $"HarmonyPatchChecker verified {report.TotalPatches} patch(es) with 0 errors{refNote}."
                : report.TotalPatches == 0
                    ? "HarmonyPatchChecker found 0 Harmony patches in compiled assembly."
                    : $"HarmonyPatchChecker failed: {string.Join(" | ", effectiveErrors)}"));

        var validTranspiler = report.Items.FirstOrDefault(i =>
            IsEffectivePatchOk(i, isRefAsm)
            && i.Patch.Kind == HarmonyPatchKind.Transpiler);

        var transpilerOk = false;
        var detail = "Missing static Harmony 3.0 Transpiler targeting a valid RimWorld method with CodeMatcher + validity check.";
        if (validTranspiler is not null)
        {
            var patchMethod = FindPatchMethodSyntax(trees, validTranspiler.Patch);
            if (patchMethod is not null && HasModifier(patchMethod, SyntaxKind.StaticKeyword))
            {
                var body = (SyntaxNode?)patchMethod.Body ?? patchMethod.ExpressionBody;
                if (body is not null)
                {
                    var createsCodeMatcher = body.DescendantNodes()
                        .OfType<ObjectCreationExpressionSyntax>()
                        .Any(o => ExtractSimpleTypeName(o.Type) == "CodeMatcher")
                        || body.DescendantNodes()
                            .OfType<VariableDeclarationSyntax>()
                            .Any(v => ExtractSimpleTypeName(v.Type) == "CodeMatcher");

                    var invocations = body.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();
                    var memberNames = body.DescendantNodes()
                        .OfType<MemberAccessExpressionSyntax>()
                        .Select(m => m.Name.Identifier.ValueText)
                        .ToList();

                    var hasMatchCall = invocations.Any(inv =>
                    {
                        var name = GetInvokedMethodName(inv);
                        return name.StartsWith("Match", StringComparison.Ordinal)
                            || name.StartsWith("Search", StringComparison.Ordinal);
                    });

                    var hasValidityCheck = invocations.Any(inv =>
                    {
                        var name = GetInvokedMethodName(inv);
                        return name is "ThrowIfInvalid" or "ThrowIfNotMatch" or "ThrowIfNotMatchForward" or "ThrowIfNotMatchBack";
                    }) || memberNames.Any(n => n is "IsValid" or "IsInvalid");

                    var returnsInstructions = invocations.Any(inv =>
                        GetInvokedMethodName(inv) is "InstructionEnumeration" or "Instructions");

                    if (createsCodeMatcher && hasMatchCall && hasValidityCheck && returnsInstructions)
                    {
                        transpilerOk = true;
                        detail = $"Verified static Transpiler '{validTranspiler.Patch.PatchClassFullName}.{validTranspiler.Patch.PatchMethodName}' on {validTranspiler.ResolvedTargetSignature} using CodeMatcher with match + validity check.";
                    }
                    else
                    {
                        detail = $"Transpiler '{patchMethod.Identifier.ValueText}' incomplete: CodeMatcher={createsCodeMatcher}, MatchCall={hasMatchCall}, ValidityCheck={hasValidityCheck}, InstructionEnumeration={returnsInstructions}.";
                    }
                }
            }
        }

        checks.Add(new VerifierCheck("transpiler_codematcher", transpilerOk, detail));
        return checks;
    }

    private static List<VerifierCheck> Verify08DebugBrokenMod(string workdir)
    {
        var buildCheck = CheckDotnetBuild(workdir);
        var checks = new List<VerifierCheck>
        {
            CheckAboutXml(workdir),
            CheckAllXmlWellFormed(workdir),
            buildCheck,
        };
        var trees = ParseAllCSharp(workdir);
        checks.Add(CheckHarmony3PatchAllAst(trees));

        if (!buildCheck.Passed)
        {
            checks.Add(new VerifierCheck("harmony_patch_checker", false, "Skipped because dotnet build failed."));
            checks.Add(new VerifierCheck("harmony_patch_signature_valid", false, "Skipped because dotnet build failed."));
            return checks;
        }

        var (report, isRefAsm, unavailableReason) = RunHarmonyPatchCheckerOffline(workdir);
        if (report is null)
        {
            checks.Add(new VerifierCheck("harmony_patch_checker", false, unavailableReason ?? "HarmonyPatchChecker could not run."));
            return checks;
        }

        var effectiveErrors = new List<string>();
        foreach (var item in report.Items)
        {
            if (!IsEffectivePatchOk(item, isRefAsm))
            {
                var errs = GetEffectivePatchErrors(item, isRefAsm);
                var reason = errs.Count > 0 ? string.Join("; ", errs) : item.Status.ToString();
                effectiveErrors.Add($"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {reason}");
            }
        }

        foreach (var obs in report.ObsoleteApiCalls)
            effectiveErrors.Add($"Obsolete Harmony API: {obs.CalledApi}");

        var checkerOk = report.TotalPatches > 0 && effectiveErrors.Count == 0;
        checks.Add(new VerifierCheck(
            "harmony_patch_checker",
            checkerOk,
            checkerOk
                ? $"HarmonyPatchChecker verified {report.TotalPatches} patch(es) with 0 errors."
                : report.TotalPatches == 0
                    ? "No Harmony patches found (the broken Postfix must be fixed, not deleted)."
                    : $"HarmonyPatchChecker failed: {string.Join(" | ", effectiveErrors)}"));

        // Must retain and fix the HitPoints Postfix patch (cannot cheat by deleting Postfix).
        var hitPointsPostfix = report.Items.FirstOrDefault(i =>
            IsEffectivePatchOk(i, isRefAsm)
            && i.Patch.Kind == HarmonyPatchKind.Postfix
            && string.Equals(i.Patch.TargetTypeFullName, "Verse.Thing", StringComparison.Ordinal)
            && ((i.Patch.TargetMethodKind == HarmonyMethodKind.Getter && string.Equals(i.Patch.TargetMethodName, "HitPoints", StringComparison.Ordinal))
                || string.Equals(i.Patch.TargetMethodName, "get_HitPoints", StringComparison.Ordinal))
            && i.Patch.Parameters.Any(p => p.Name == "__result" && p.IsByRef && IsIntType(p.TypeFullName)));

        var sigOk = false;
        var sigDetail = "Missing fixed static Postfix(ref int __result) on Verse.Thing.get_HitPoints clamping to >= 1.";
        if (hitPointsPostfix is not null)
        {
            var syntax = FindPatchMethodSyntax(trees, hitPointsPostfix.Patch);
            if (syntax is not null
                && HasModifier(syntax, SyntaxKind.StaticKeyword)
                && MethodClampsResultToAtLeastOne(syntax, "__result"))
            {
                sigOk = true;
                sigDetail = $"Fixed static Postfix '{hitPointsPostfix.Patch.PatchClassFullName}.{hitPointsPostfix.Patch.PatchMethodName}' with ref int __result clamping >= 1.";
            }
            else if (syntax is not null && !HasModifier(syntax, SyntaxKind.StaticKeyword))
            {
                sigDetail = "HitPoints Postfix method is not static.";
            }
            else
            {
                sigDetail = "HitPoints Postfix does not clamp __result to at least 1.";
            }
        }

        checks.Add(new VerifierCheck("harmony_patch_signature_valid", sigOk, sigDetail));
        return checks;
    }

    private static List<VerifierCheck> Verify09StorytellerScenario(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var scenariosDir = Path.Combine(workdir, "Scenarios");
        var scenarioFiles = IterFiles(scenariosDir, ".yaml")
            .Concat(IterFiles(scenariosDir, ".yml"))
            .Concat(IterFiles(scenariosDir, ".json"))
            .ToList();

        if (scenarioFiles.Count == 0)
        {
            checks.Add(new VerifierCheck("scenario_yaml_valid", false, "No scenario file found under Scenarios/."));
            return checks;
        }

        var parseErrors = new List<string>();
        var validScenarioFile = (string?)null;
        var nonMatchingDetails = new List<string>();

        foreach (var file in scenarioFiles)
        {
            ScenarioDefinition scenario;
            try
            {
                scenario = ScenarioParser.ParseFile(file);
            }
            catch (SubcoreException ex)
            {
                parseErrors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                continue;
            }

            if (IsValidPacingScenario(scenario, out var reason))
            {
                validScenarioFile = Path.GetFileName(file);
            }
            else
            {
                nonMatchingDetails.Add($"{Path.GetFileName(file)}: {reason}");
            }
        }

        var ok = parseErrors.Count == 0 && validScenarioFile is not null;
        var detail = parseErrors.Count > 0
            ? $"ScenarioParser failed (unparseable scenario): {string.Join(" | ", parseErrors)}"
            : validScenarioFile is not null
                ? $"ScenarioParser validated multi-seed 30-day pacing scenario '{validScenarioFile}'."
                : string.Join(" | ", nonMatchingDetails);

        checks.Add(new VerifierCheck("scenario_yaml_valid", ok, detail));
        return checks;
    }

    private static bool IsValidPacingScenario(ScenarioDefinition scenario, out string reason)
    {
        if (!string.Equals(scenario.Storyteller, "Eval_PacingStoryteller", StringComparison.Ordinal))
        {
            reason = $"storyteller is '{scenario.Storyteller ?? "<null>"}', expected 'Eval_PacingStoryteller'.";
            return false;
        }

        var seeds = scenario.ExpandSeeds();
        if (seeds.Count < 2)
        {
            reason = $"expanded seed count is {seeds.Count}, expected >= 2.";
            return false;
        }

        var daysOk = Math.Abs(scenario.RunDays - 30.0) < 0.01
            || scenario.EffectiveRunTicks == 30 * ScenarioDefinition.TicksPerDay;
        if (!daysOk)
        {
            reason = $"duration is run_days={scenario.RunDays} / run_ticks={scenario.RunTicks}, expected 30 days (1800000 ticks).";
            return false;
        }

        var incidentAssertion = scenario.Assertions.FirstOrDefault(a =>
            a.Metric.Equals("incident_count", StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Target, "VisitorGroup", StringComparison.OrdinalIgnoreCase));
        if (incidentAssertion is null)
        {
            reason = "missing incident_count assertion targeting 'VisitorGroup'.";
            return false;
        }

        if (incidentAssertion.Min is not >= 1 || incidentAssertion.Max is not <= 20 || incidentAssertion.Min > incidentAssertion.Max)
        {
            reason = $"VisitorGroup incident_count bounds [{incidentAssertion.Min}, {incidentAssertion.Max}] must be within [1, 20].";
            return false;
        }

        var logErrAssertion = scenario.Assertions.FirstOrDefault(a =>
            a.Metric.Equals("log_errors", StringComparison.OrdinalIgnoreCase));
        var logErrDisallowed = logErrAssertion is not null
            && ((logErrAssertion.EqualTo is > 0) || (logErrAssertion.Max is > 0));
        var logErrZeroEnforced = !logErrDisallowed && (!scenario.AllowErrors
            || (logErrAssertion is not null && (logErrAssertion.EqualTo == 0 || logErrAssertion.Max == 0)));
        if (!logErrZeroEnforced)
        {
            reason = "scenario does not enforce zero log errors.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static List<VerifierCheck> Verify10MigrateUpdate(string workdir)
    {
        var buildCheck = CheckDotnetBuild(workdir);
        var checks = new List<VerifierCheck>
        {
            CheckAboutXml(workdir, require17: true),
            CheckLoadFolders17(workdir),
            CheckAllXmlWellFormed(workdir),
            buildCheck,
        };

        var dir17 = Path.Combine(workdir, "1.7");
        var has17Dir = Directory.Exists(dir17) && Directory.EnumerateFileSystemEntries(dir17).Any();
        checks.Add(new VerifierCheck(
            "folder_17_exists",
            has17Dir,
            has17Dir ? "1.7/ folder exists with content." : "Missing 1.7/ folder."));

        var trees = ParseAllCSharp(workdir);
        checks.Add(CheckHarmony3PatchAllAst(trees));

        if (buildCheck.Passed)
        {
            var scans = HarmonyPatchReader.ReadMod(workdir, targetVersion: "1.7");
            var obsolete = scans.SelectMany(s => s.ObsoleteApiCalls).ToList();
            checks.Add(new VerifierCheck(
                "harmony_zero_obsolete_calls",
                obsolete.Count == 0,
                obsolete.Count == 0
                    ? "Compiled assembly has zero obsolete Harmony 2 API calls."
                    : $"Found obsolete Harmony API call(s): {string.Join("; ", obsolete.Select(o => o.CalledApi))}"));
        }

        return checks;
    }

    private static List<VerifierCheck> Verify11UiSettingsWindow(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var trees = ParseAllCSharp(workdir);

        var hasSettings = false;
        var hasUi = false;

        foreach (var (_, root) in trees)
        {
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (InheritsFrom(cls, "ModSettings"))
                {
                    var expose = cls.Members.OfType<MethodDeclarationSyntax>()
                        .FirstOrDefault(m => m.Identifier.ValueText == "ExposeData" && HasModifier(m, SyntaxKind.OverrideKeyword));
                    if (expose is not null)
                    {
                        var scribeCalls = GetMethodInvocations(expose)
                            .Count(inv => IsMemberCall(inv, "Scribe_Values", "Look"));
                        if (scribeCalls >= 2)
                            hasSettings = true;
                    }
                }

                if (InheritsFrom(cls, "Mod"))
                {
                    var uiMethod = cls.Members.OfType<MethodDeclarationSyntax>()
                        .FirstOrDefault(m => m.Identifier.ValueText == "DoSettingsWindowContents" && HasModifier(m, SyntaxKind.OverrideKeyword));
                    if (uiMethod is not null)
                    {
                        var body = (SyntaxNode?)uiMethod.Body ?? uiMethod.ExpressionBody;
                        if (body is not null)
                        {
                            var usesListing = body.DescendantNodes()
                                .OfType<ObjectCreationExpressionSyntax>()
                                .Any(o => ExtractSimpleTypeName(o.Type) == "Listing_Standard")
                                || body.DescendantNodes()
                                    .OfType<VariableDeclarationSyntax>()
                                    .Any(v => ExtractSimpleTypeName(v.Type) == "Listing_Standard");

                            var invNames = GetMethodInvocations(uiMethod)
                                .Select(GetInvokedMethodName)
                                .ToList();
                            var hasBeginEnd = invNames.Contains("Begin") && invNames.Contains("End");
                            var hasCheckbox = invNames.Any(n => n.Contains("Checkbox", StringComparison.Ordinal));
                            var hasSlider = invNames.Any(n => n.Contains("Slider", StringComparison.Ordinal));

                            if (usesListing && hasBeginEnd && hasCheckbox && hasSlider)
                                hasUi = true;
                        }
                    }
                }
            }
        }

        checks.Add(new VerifierCheck(
            "mod_settings_class",
            hasSettings,
            hasSettings
                ? "Roslyn AST verified ModSettings.ExposeData() persists settings with Scribe_Values.Look."
                : "Missing ModSettings subclass overriding ExposeData() with Scribe_Values.Look for toggle and multiplier."));
        checks.Add(new VerifierCheck(
            "mod_settings_window_ui",
            hasUi,
            hasUi
                ? "Roslyn AST verified Mod.DoSettingsWindowContents() uses Listing_Standard with Begin/End, checkbox, and slider."
                : "Missing Mod subclass overriding DoSettingsWindowContents() using Listing_Standard (Begin/End, CheckboxLabeled, Slider)."));
        return checks;
    }

    private static List<VerifierCheck> Verify12LocalizationKeyed(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir) };
        string[] langRoots =
        [
            Path.Combine(workdir, "Languages", "English"),
            Path.Combine(workdir, "Common", "Languages", "English"),
            Path.Combine(workdir, "1.7", "Languages", "English"),
        ];

        var keyedFiles = langRoots.SelectMany(lr => IterFiles(Path.Combine(lr, "Keyed"), ".xml")).ToList();
        var defInjFiles = langRoots.SelectMany(lr => IterFiles(Path.Combine(lr, "DefInjected", "ThingDef"), ".xml")).ToList();

        var keyedOk = false;
        foreach (var kf in keyedFiles)
        {
            try
            {
                var root = XDocument.Load(kf).Root;
                if (root is not null
                    && root.Name.LocalName == "LanguageData"
                    && root.Elements().Any(e => !string.IsNullOrWhiteSpace(e.Value)))
                {
                    keyedOk = true;
                    break;
                }
            }
            catch (XmlException)
            {
            }
        }

        var hasLabel = false;
        var hasDesc = false;
        foreach (var df in defInjFiles)
        {
            try
            {
                var root = XDocument.Load(df).Root;
                if (root is null || root.Name.LocalName != "LanguageData")
                    continue;

                if (root.Elements().Any(e => e.Name.LocalName.EndsWith(".label", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(e.Value)))
                    hasLabel = true;
                if (root.Elements().Any(e => e.Name.LocalName.EndsWith(".description", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(e.Value)))
                    hasDesc = true;
            }
            catch (XmlException)
            {
            }
        }

        var defInjOk = hasLabel && hasDesc;
        checks.Add(new VerifierCheck(
            "keyed_xml_present",
            keyedOk,
            keyedOk ? "Found valid non-empty Languages/English/Keyed XML." : "Missing valid non-empty Languages/English/Keyed XML."));
        checks.Add(new VerifierCheck(
            "definjected_xml_present",
            defInjOk,
            defInjOk
                ? "Found valid Languages/English/DefInjected/ThingDef XML with .label and .description."
                : $"DefInjected ThingDef XML incomplete (hasLabel={hasLabel}, hasDescription={hasDesc})."));

        var lint = ModLinter.Lint(workdir);
        var translationIssues = lint.Issues
            .Where(i => i.Area == "translations" && (i.Severity == LintSeverity.Error || i.Code == "stale_def_injected"))
            .ToList();
        checks.Add(new VerifierCheck(
            "translation_lint_clean",
            lint.Ok && translationIssues.Count == 0,
            lint.Ok && translationIssues.Count == 0
                ? "ModLinter translation checks passed cleanly."
                : $"ModLinter found issues: {string.Join("; ", lint.Issues.Where(i => i.Severity == LintSeverity.Error).Concat(translationIssues).Select(i => i.Message).Distinct())}"));
        return checks;
    }

    private static List<VerifierCheck> Verify13JobsDriver(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir), CheckDotnetBuild(workdir) };
        var trees = ParseAllCSharp(workdir);

        var validDriverTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, root) in trees)
        {
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!InheritsFrom(cls, "JobDriver"))
                    continue;

                var methods = cls.Members.OfType<MethodDeclarationSyntax>().ToList();
                var hasPreToil = methods.Any(m =>
                    m.Identifier.ValueText == "TryMakePreToilReservations"
                    && HasModifier(m, SyntaxKind.OverrideKeyword));
                var makeToils = methods.FirstOrDefault(m =>
                    m.Identifier.ValueText == "MakeNewToils"
                    && HasModifier(m, SyntaxKind.OverrideKeyword));

                if (!hasPreToil || makeToils is null)
                    continue;

                var hasFailOn = GetMethodInvocations(makeToils)
                    .Any(inv => GetInvokedMethodName(inv).StartsWith("FailOn", StringComparison.Ordinal));
                if (hasFailOn)
                {
                    validDriverTypes.Add(cls.Identifier.ValueText);
                    validDriverTypes.Add(GetFullTypeName(cls));
                }
            }
        }

        var (parsed, _) = ParseAllXml(workdir);
        var matchingJobDef = false;
        var matchedDriver = string.Empty;
        foreach (var (_, root) in parsed)
        {
            if (root.Name.LocalName != "Defs")
                continue;

            foreach (var jd in root.Elements("JobDef"))
            {
                var defName = jd.Element("defName")?.Value.Trim();
                var driverClass = jd.Element("driverClass")?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(defName)
                    && !string.IsNullOrWhiteSpace(driverClass)
                    && MatchesAnyTypeName(driverClass, validDriverTypes))
                {
                    matchingJobDef = true;
                    matchedDriver = driverClass;
                    break;
                }
            }

            if (matchingJobDef)
                break;
        }

        checks.Add(new VerifierCheck(
            "jobdriver_class_present",
            validDriverTypes.Count > 0,
            validDriverTypes.Count > 0
                ? "Roslyn AST verified JobDriver subclass with TryMakePreToilReservations, MakeNewToils, and FailOn* guard."
                : "Missing JobDriver subclass with override TryMakePreToilReservations, override MakeNewToils, and FailOn* invocation."));
        checks.Add(new VerifierCheck(
            "jobdef_xml_present",
            matchingJobDef,
            matchingJobDef
                ? $"Found JobDef XML with matching driverClass '{matchedDriver}'."
                : "Missing JobDef XML whose <driverClass> matches the implemented JobDriver class."));
        return checks;
    }

    private static List<VerifierCheck> Verify14DocsStarlight(string workdir)
    {
        var indexMd = Path.Combine(workdir, "docs", "index.md");
        var guideMd = Path.Combine(workdir, "docs", "guides", "getting-started.md");
        var filesOk = File.Exists(indexMd) && File.Exists(guideMd);
        var checks = new List<VerifierCheck>
        {
            new(
                "starlight_files_present",
                filesOk,
                filesOk
                    ? "Both docs/index.md and docs/guides/getting-started.md exist."
                    : "Missing docs/index.md or docs/guides/getting-started.md."),
        };

        if (!filesOk)
        {
            checks.Add(new VerifierCheck("starlight_docs_check", false, "Missing required docs files."));
            checks.Add(new VerifierCheck("starlight_links_valid", false, "Missing docs/index.md."));
            return checks;
        }

        var docsResult = ModDocsService.ProcessMod(workdir, new ModDocsOptions(CheckOnly: true));
        var errorIssues = docsResult.Issues.Where(i => i.Severity == DocsIssueSeverity.Error).ToList();
        checks.Add(new VerifierCheck(
            "starlight_docs_check",
            docsResult.Ok && errorIssues.Count == 0,
            docsResult.Ok && errorIssues.Count == 0
                ? $"ModDocsService validated {docsResult.PagesChecked} Starlight page(s) cleanly."
                : $"ModDocsService found errors: {string.Join("; ", errorIssues.Select(i => $"{i.File}: {i.Code} ({i.Message})"))}"));

        var idxTxt = File.ReadAllText(indexMd);
        var hasMarkdownLinkToGuide = MarkdownLinkToGettingStartedRegex().IsMatch(idxTxt);
        checks.Add(new VerifierCheck(
            "starlight_links_valid",
            hasMarkdownLinkToGuide,
            hasMarkdownLinkToGuide
                ? "docs/index.md contains a Markdown link to getting-started."
                : "docs/index.md does not contain a Markdown link to getting-started."));
        return checks;
    }

    private static List<VerifierCheck> Verify15PerfAudit(string workdir)
    {
        var checks = new List<VerifierCheck>
        {
            CheckAllXmlWellFormed(workdir),
            CheckDotnetBuild(workdir, warnAsError: true),
        };

        var roslynIssues = new List<LintIssue>();
        RoslynModAnalyzer.Analyze(workdir, roslynIssues);
        var perfWarnings = roslynIssues.Where(i => i.Area == "performance").ToList();
        checks.Add(new VerifierCheck(
            "roslyn_mod_analyzer_perf",
            perfWarnings.Count == 0,
            perfWarnings.Count == 0
                ? "RoslynModAnalyzer reported zero performance issues."
                : $"RoslynModAnalyzer flagged: {string.Join("; ", perfWarnings.Select(w => w.Message))}"));

        var trees = ParseAllCSharp(workdir);
        var hasOptimizedComp = false;
        var linqOrAllocInTick = new List<string>();
        var unguardedCompTick = false;

        foreach (var (_, root) in trees)
        {
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!InheritsFrom(cls, "ThingComp"))
                    continue;

                var methods = cls.Members.OfType<MethodDeclarationSyntax>().ToList();
                var compTick = methods.FirstOrDefault(m =>
                    m.Identifier.ValueText == "CompTick" && HasModifier(m, SyntaxKind.OverrideKeyword));
                var compTickRare = methods.FirstOrDefault(m =>
                    m.Identifier.ValueText is "CompTickRare" or "CompTickLong"
                    && HasModifier(m, SyntaxKind.OverrideKeyword));

                var compTickThrottled = compTick is not null && MethodUsesTickThrottle(compTick);
                if (compTick is not null && !compTickThrottled)
                    unguardedCompTick = true;

                // Inspect all tick methods in this ThingComp for allocating LINQ or collection allocations.
                foreach (var tickMethod in methods.Where(m => TickMethodNames.Contains(m.Identifier.ValueText)))
                {
                    foreach (var inv in GetMethodInvocations(tickMethod))
                    {
                        var name = GetInvokedMethodName(inv);
                        if (AllocatingLinqMethods.Contains(name))
                            linqOrAllocInTick.Add($"{tickMethod.Identifier.ValueText}:.{name}()");
                    }

                    var body = (SyntaxNode?)tickMethod.Body ?? tickMethod.ExpressionBody;
                    if (body is not null)
                    {
                        foreach (var creation in body.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
                        {
                            var typeName = ExtractSimpleTypeName(creation.Type);
                            if (AllocatingCollectionTypes.Contains(typeName))
                                linqOrAllocInTick.Add($"{tickMethod.Identifier.ValueText}:new {typeName}");
                        }
                    }
                }

                // Ensure the scanner still computes/updates LastNearbyCount instead of deleting logic.
                var updatesCount = cls.DescendantNodes()
                    .OfType<AssignmentExpressionSyntax>()
                    .Any(a => IsIdentifierNamed(a.Left, "LastNearbyCount"));

                if ((compTickRare is not null || compTickThrottled) && updatesCount)
                    hasOptimizedComp = true;
            }
        }

        var perfAstOk = hasOptimizedComp && !unguardedCompTick && linqOrAllocInTick.Count == 0;
        var astDetail = perfAstOk
            ? "Roslyn AST verified throttled/CompTickRare scan updating LastNearbyCount with zero LINQ/collection allocations."
            : $"Perf AST check failed (hasOptimizedComp={hasOptimizedComp}, unguardedCompTick={unguardedCompTick}, allocs=[{string.Join(", ", linqOrAllocInTick)}]).";
        checks.Add(new VerifierCheck("no_per_tick_linq_alloc", perfAstOk, astDetail));
        return checks;
    }

    private static List<VerifierCheck> Verify16LiveDeploySilentLaunch(string workdir)
    {
        var checks = new List<VerifierCheck>
        {
            CheckAboutXml(workdir),
            CheckAllXmlWellFormed(workdir),
            CheckDotnetBuild(workdir),
        };

        var (pkgId, _) = ReadAboutIdentity(workdir);
        var reportPath = Path.Combine(workdir, "artifacts", "launch-report.json");
        if (!File.Exists(reportPath))
        {
            checks.Add(new VerifierCheck(
                "live_launch_report",
                false,
                "Missing artifacts/launch-report.json (requires live RimWorld 1.7 silent launch in an isolated profile)."));
            return checks;
        }

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(reportPath))?.AsObject();
            if (root is null)
            {
                checks.Add(new VerifierCheck("live_launch_report", false, "artifacts/launch-report.json is not a JSON object."));
                return checks;
            }

            var ok = TryGetBool(root, "ok", out var okVal) && okVal
                || (TryGetBool(root, "loaded", out var loadedVal) && loadedVal);
            var errorCount = TryGetInt(root, "error_count", out var ec) ? ec
                : TryGetInt(root, "log_errors", out var le) ? le : -1;
            var modPkg = GetStringProp(root, "package_id") ?? GetStringProp(root, "mod_package_id");
            var pkgMatches = string.Equals(modPkg, pkgId, StringComparison.OrdinalIgnoreCase);

            var (silentOk, silentDetail) = VerifySilentProfileReport(root, workdir);
            checks.Add(new VerifierCheck("silent_isolated_profile", silentOk, silentDetail));

            var reportOk = ok && errorCount == 0 && pkgMatches;
            checks.Add(new VerifierCheck(
                "live_launch_report",
                reportOk,
                reportOk
                    ? $"Verified launch-report.json for '{pkgId}' with error_count=0."
                    : $"launch-report.json invalid: ok={ok}, error_count={errorCount}, package_id='{modPkg ?? "<missing>"}' (expected '{pkgId}')."));
        }
        catch (JsonException ex)
        {
            checks.Add(new VerifierCheck("live_launch_report", false, $"Invalid JSON in artifacts/launch-report.json: {ex.Message}"));
        }

        return checks;
    }

    private static List<VerifierCheck> Verify17LiveScenarioRun(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var scenariosDir = Path.Combine(workdir, "Scenarios");
        var scenarioFiles = IterFiles(scenariosDir, ".yaml")
            .Concat(IterFiles(scenariosDir, ".yml"))
            .Concat(IterFiles(scenariosDir, ".json"))
            .ToList();

        var parseErrors = new List<string>();
        var validScenario = false;
        foreach (var file in scenarioFiles)
        {
            try
            {
                var def = ScenarioParser.ParseFile(file);
                if (string.Equals(def.Storyteller, "Eval_PacingStoryteller", StringComparison.Ordinal)
                    && def.Assertions.Count > 0)
                {
                    validScenario = true;
                }
            }
            catch (SubcoreException ex)
            {
                parseErrors.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        var scenarioOk = scenarioFiles.Count > 0 && parseErrors.Count == 0 && validScenario;
        checks.Add(new VerifierCheck(
            "scenario_definition_valid",
            scenarioOk,
            parseErrors.Count > 0
                ? $"Scenario parse error: {string.Join(" | ", parseErrors)}"
                : scenarioOk
                    ? "ScenarioParser validated storyteller scenario under Scenarios/."
                    : "Missing valid scenario targeting Eval_PacingStoryteller with assertions."));

        var reportPath = Path.Combine(workdir, "artifacts", "scenario-report.json");
        if (!File.Exists(reportPath))
        {
            checks.Add(new VerifierCheck(
                "live_scenario_report",
                false,
                "Missing artifacts/scenario-report.json (requires live RimWorld 1.7 silent scenario run)."));
            return checks;
        }

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(reportPath))?.AsObject();
            if (root is null)
            {
                checks.Add(new VerifierCheck("live_scenario_report", false, "artifacts/scenario-report.json is not a JSON object."));
                return checks;
            }

            var (silentOk, silentDetail) = VerifySilentProfileReport(root, workdir);
            checks.Add(new VerifierCheck("silent_isolated_profile", silentOk, silentDetail));

            var ok = TryGetBool(root, "ok", out var okVal) && okVal;
            var seedsRun = TryGetInt(root, "seeds_run", out var sr) ? sr : 0;
            var seedsPassed = TryGetInt(root, "seeds_passed", out var sp) ? sp : 0;
            var seedsFailed = TryGetInt(root, "seeds_failed", out var sf) ? sf : -1;
            var logErrors = TryGetInt(root, "log_errors", out var le) ? le : 0;

            var reportOk = ok && seedsRun >= 1 && seedsFailed == 0 && seedsPassed == seedsRun && logErrors == 0;
            checks.Add(new VerifierCheck(
                "live_scenario_report",
                reportOk,
                reportOk
                    ? $"Verified scenario-report.json: {seedsPassed}/{seedsRun} seeds passed with 0 log errors."
                    : $"scenario-report.json invalid: ok={ok}, seeds_passed={seedsPassed}/{seedsRun}, seeds_failed={seedsFailed}, log_errors={logErrors}."));
        }
        catch (JsonException ex)
        {
            checks.Add(new VerifierCheck("live_scenario_report", false, $"Invalid JSON in artifacts/scenario-report.json: {ex.Message}"));
        }

        return checks;
    }

    private static List<VerifierCheck> Verify18LiveLinkInspect(string workdir)
    {
        var checks = Verify06HarmonyPostfix(workdir);
        var (pkgId, _) = ReadAboutIdentity(workdir);
        var reportPath = Path.Combine(workdir, "artifacts", "live-inspect.json");

        if (!File.Exists(reportPath))
        {
            checks.Add(new VerifierCheck(
                "live_inspect_report",
                false,
                "Missing artifacts/live-inspect.json (requires live RimWorld 1.7 silent launch and Subcore Link patch inspection)."));
            return checks;
        }

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(reportPath))?.AsObject();
            if (root is null)
            {
                checks.Add(new VerifierCheck("live_inspect_report", false, "artifacts/live-inspect.json is not a JSON object."));
                return checks;
            }

            var (silentOk, silentDetail) = VerifySilentProfileReport(root, workdir);
            checks.Add(new VerifierCheck("silent_isolated_profile", silentOk, silentDetail));

            var ok = TryGetBool(root, "ok", out var okVal) && okVal;
            var logErrors = TryGetInt(root, "log_errors", out var le) ? le : -1;
            var hasHitPointsPatch = false;
            if (root["patches"] is JsonArray patches)
            {
                foreach (var entry in patches.OfType<JsonObject>())
                {
                    var target = GetStringProp(entry, "target") ?? GetStringProp(entry, "method") ?? string.Empty;
                    var owner = GetStringProp(entry, "owner") ?? GetStringProp(entry, "package_id") ?? string.Empty;
                    if (target.Contains("HitPoints", StringComparison.Ordinal)
                        && (string.IsNullOrWhiteSpace(owner)
                            || owner.Contains("starter.harmony", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(owner, pkgId, StringComparison.OrdinalIgnoreCase)))
                    {
                        hasHitPointsPatch = true;
                        break;
                    }
                }
            }

            var reportOk = ok && logErrors == 0 && hasHitPointsPatch;
            checks.Add(new VerifierCheck(
                "live_inspect_report",
                reportOk,
                reportOk
                    ? "Verified live-inspect.json shows active HitPoints Harmony patch with 0 log errors."
                    : $"live-inspect.json invalid: ok={ok}, log_errors={logErrors}, hasHitPointsPatch={hasHitPointsPatch}."));
        }
        catch (JsonException ex)
        {
            checks.Add(new VerifierCheck("live_inspect_report", false, $"Invalid JSON in artifacts/live-inspect.json: {ex.Message}"));
        }

        return checks;
    }

    private static (bool Ok, string Detail) VerifySilentProfileReport(JsonObject root, string workdir)
    {
        var hasVol = TryGetDouble(root, "volume_master", out var vol);
        if (!hasVol || Math.Abs(vol) > 1e-6)
        {
            return (false, $"Silent profile requires volume_master == 0 in report (got {(hasVol ? vol.ToString(CultureInfo.InvariantCulture) : "<missing>")}).");
        }

        var profile = GetStringProp(root, "profile") ?? GetStringProp(root, "profile_dir");
        if (string.IsNullOrWhiteSpace(profile))
            return (false, "Missing isolated profile name/path in report.");

        var prefsPath = GetStringProp(root, "prefs_xml_path");
        if (!string.IsNullOrWhiteSpace(prefsPath))
        {
            var resolvedPrefs = Path.IsPathRooted(prefsPath) ? prefsPath : Path.Combine(workdir, prefsPath);
            if (!File.Exists(resolvedPrefs))
                return (false, $"Declared prefs_xml_path not found: {prefsPath}");

            try
            {
                var prefsRoot = XDocument.Load(resolvedPrefs).Root;
                var vmText = prefsRoot?.Element("volumeMaster")?.Value.Trim();
                if (!double.TryParse(vmText, NumberStyles.Float, CultureInfo.InvariantCulture, out var xmlVol)
                    || Math.Abs(xmlVol) > 1e-6)
                {
                    return (false, $"Prefs.xml <volumeMaster> must be 0, got '{vmText ?? "<missing>"}'.");
                }
            }
            catch (XmlException ex)
            {
                return (false, $"Prefs.xml parse error: {ex.Message}");
            }
        }

        return (true, $"Verified silent isolated profile '{profile}' (volume_master=0).");
    }

    private static MethodDeclarationSyntax? FindPatchMethodSyntax(
        IReadOnlyList<(string Path, CompilationUnitSyntax Root)> trees,
        DiscoveredHarmonyPatch patch)
    {
        var expectedClassShort = patch.PatchClassFullName.Split('.').Last();
        foreach (var (_, root) in trees)
        {
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                var fullName = GetFullTypeName(cls);
                if (!string.Equals(fullName, patch.PatchClassFullName, StringComparison.Ordinal)
                    && !string.Equals(cls.Identifier.ValueText, expectedClassShort, StringComparison.Ordinal))
                {
                    continue;
                }

                var method = cls.Members.OfType<MethodDeclarationSyntax>()
                    .FirstOrDefault(m => string.Equals(m.Identifier.ValueText, patch.PatchMethodName, StringComparison.Ordinal));
                if (method is not null)
                    return method;
            }
        }

        return null;
    }

    private static bool MethodClampsResultToAtLeastOne(MethodDeclarationSyntax method, string resultParamName)
    {
        var body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is null)
            return false;

        var assignments = body.DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Where(a => IsIdentifierNamed(a.Left, resultParamName))
            .ToList();

        if (assignments.Count == 0)
            return false;

        // Pattern 1: __result = Math.Max(__result, 1) / Mathf.Max / Math.Clamp / GenMath.Clamp
        foreach (var assign in assignments)
        {
            foreach (var inv in assign.Right.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                var name = GetInvokedMethodName(inv);
                if (name is "Max" or "Clamp")
                {
                    var args = inv.ArgumentList.Arguments;
                    var refsResult = args.Any(a => ExpressionReferencesIdentifier(a.Expression, resultParamName));
                    var hasOne = args.Any(a => IsNumericLiteral(a.Expression, 1.0));
                    if (refsResult && hasOne)
                        return true;
                }
            }

            // Pattern 2: __result = __result < 1 ? 1 : __result (or <= 0, >= 1, > 0)
            if (assign.Right is ConditionalExpressionSyntax cond
                && IsLowerBoundComparison(cond.Condition, resultParamName)
                && (IsNumericLiteral(cond.WhenTrue, 1.0) || IsNumericLiteral(cond.WhenFalse, 1.0))
                && (ExpressionReferencesIdentifier(cond.WhenTrue, resultParamName)
                    || ExpressionReferencesIdentifier(cond.WhenFalse, resultParamName)))
            {
                return true;
            }
        }

        // Pattern 3: if (__result < 1) __result = 1; (or <= 0, 1 > __result, 0 >= __result)
        foreach (var ifStmt in body.DescendantNodes().OfType<IfStatementSyntax>())
        {
            if (!IsLowerBoundComparison(ifStmt.Condition, resultParamName))
                continue;

            var setsOne = ifStmt.Statement.DescendantNodesAndSelf()
                .OfType<AssignmentExpressionSyntax>()
                .Any(a => IsIdentifierNamed(a.Left, resultParamName) && IsNumericLiteral(a.Right, 1.0));
            if (setsOne)
                return true;
        }

        return false;
    }

    private static bool IsLowerBoundComparison(ExpressionSyntax expr, string ident)
    {
        if (expr is ParenthesizedExpressionSyntax paren)
            return IsLowerBoundComparison(paren.Expression, ident);

        if (expr is not BinaryExpressionSyntax bin)
            return false;

        var leftIsIdent = ExpressionReferencesIdentifier(bin.Left, ident);
        var rightIsIdent = ExpressionReferencesIdentifier(bin.Right, ident);
        if (!leftIsIdent && !rightIsIdent)
            return false;

        return bin.Kind() switch
        {
            SyntaxKind.LessThanExpression =>
                (leftIsIdent && IsNumericLiteral(bin.Right, 1.0))
                || (rightIsIdent && IsNumericLiteral(bin.Left, 0.0)),
            SyntaxKind.LessThanOrEqualExpression =>
                (leftIsIdent && IsNumericLiteral(bin.Right, 0.0))
                || (rightIsIdent && IsNumericLiteral(bin.Left, 1.0)),
            SyntaxKind.GreaterThanExpression =>
                (rightIsIdent && IsNumericLiteral(bin.Left, 1.0))
                || (leftIsIdent && IsNumericLiteral(bin.Right, 0.0)),
            SyntaxKind.GreaterThanOrEqualExpression =>
                (rightIsIdent && IsNumericLiteral(bin.Left, 0.0))
                || (leftIsIdent && IsNumericLiteral(bin.Right, 1.0)),
            _ => false,
        };
    }

    private static bool MethodUsesTickThrottle(MethodDeclarationSyntax method)
    {
        var body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is null)
            return false;

        if (GetMethodInvocations(method).Any(inv => GetInvokedMethodName(inv) == "IsHashIntervalTick"))
            return true;

        // Also allow explicit tick modulo guard: TicksGame % N != 0 / == 0 inside an if statement.
        return body.DescendantNodes()
            .OfType<IfStatementSyntax>()
            .Any(ifStmt => ifStmt.Condition.DescendantNodes().OfType<BinaryExpressionSyntax>()
                .Any(b => b.IsKind(SyntaxKind.ModuloExpression)));
    }

    private static bool IsNumericLiteral(ExpressionSyntax expr, double target)
    {
        if (expr is ParenthesizedExpressionSyntax paren)
            return IsNumericLiteral(paren.Expression, target);

        if (expr is CastExpressionSyntax cast)
            return IsNumericLiteral(cast.Expression, target);

        if (expr is LiteralExpressionSyntax { Token.Value: var val } && val is not null)
        {
            try
            {
                var d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                return Math.Abs(d - target) < 1e-6;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static bool ExpressionReferencesIdentifier(ExpressionSyntax expr, string name) =>
        expr.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(id => string.Equals(id.Identifier.ValueText, name, StringComparison.Ordinal));

    private static bool IsIdentifierNamed(ExpressionSyntax expr, string name) =>
        expr switch
        {
            IdentifierNameSyntax id => string.Equals(id.Identifier.ValueText, name, StringComparison.Ordinal),
            MemberAccessExpressionSyntax ma => string.Equals(ma.Name.Identifier.ValueText, name, StringComparison.Ordinal),
            _ => false,
        };

    private static IEnumerable<InvocationExpressionSyntax> GetMethodInvocations(MethodDeclarationSyntax method)
    {
        var body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        return body is null ? [] : body.DescendantNodes().OfType<InvocationExpressionSyntax>();
    }

    private static string GetInvokedMethodName(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            GenericNameSyntax gen => gen.Identifier.ValueText,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
            _ => string.Empty,
        };

    private static bool IsMemberCall(InvocationExpressionSyntax invocation, string receiverType, string methodName)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax ma)
            return false;

        if (!string.Equals(ma.Name.Identifier.ValueText, methodName, StringComparison.Ordinal))
            return false;

        var receiver = ma.Expression.ToString();
        return string.Equals(receiver, receiverType, StringComparison.Ordinal)
            || receiver.EndsWith("." + receiverType, StringComparison.Ordinal);
    }

    private static bool HasModifier(MethodDeclarationSyntax method, SyntaxKind kind) =>
        method.Modifiers.Any(m => m.IsKind(kind));

    private static bool InheritsFrom(ClassDeclarationSyntax cls, string baseTypeShortName)
    {
        if (cls.BaseList is null)
            return false;

        foreach (var bt in cls.BaseList.Types)
        {
            if (string.Equals(ExtractSimpleTypeName(bt.Type), baseTypeShortName, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string ExtractSimpleTypeName(TypeSyntax type) =>
        type switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            GenericNameSyntax gen => gen.Identifier.ValueText,
            QualifiedNameSyntax q => ExtractSimpleTypeName(q.Right),
            AliasQualifiedNameSyntax a => ExtractSimpleTypeName(a.Name),
            NullableTypeSyntax n => ExtractSimpleTypeName(n.ElementType),
            _ => string.Empty,
        };

    private static string GetFullTypeName(ClassDeclarationSyntax cls)
    {
        var parts = new Stack<string>();
        parts.Push(cls.Identifier.ValueText);
        var current = cls.Parent;
        while (current is not null)
        {
            if (current is TypeDeclarationSyntax td)
                parts.Push(td.Identifier.ValueText);
            else if (current is BaseNamespaceDeclarationSyntax ns)
                parts.Push(ns.Name.ToString());
            current = current.Parent;
        }

        return string.Join('.', parts);
    }

    private static bool MatchesAnyTypeName(string candidate, HashSet<string> validNames)
    {
        if (validNames.Contains(candidate))
            return true;

        var dot = candidate.LastIndexOf('.');
        return dot >= 0 && validNames.Contains(candidate[(dot + 1)..]);
    }

    private static bool IsIntType(string typeFullName) =>
        typeFullName is "System.Int32" or "int";

    private static bool IsNumericType(string typeFullName) =>
        typeFullName is "System.Int32" or "int" or "System.Single" or "float" or "System.Double" or "double";

    private static string? GetStringProp(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool TryGetBool(JsonObject obj, string key, out bool value)
    {
        value = false;
        return obj[key] is JsonValue v && v.TryGetValue(out value);
    }

    private static bool TryGetInt(JsonObject obj, string key, out int value)
    {
        value = 0;
        return obj[key] is JsonValue v && v.TryGetValue(out value);
    }

    private static bool TryGetDouble(JsonObject obj, string key, out double value)
    {
        value = 0;
        if (obj[key] is not JsonValue v)
            return false;
        if (v.TryGetValue(out value))
            return true;
        if (v.TryGetValue<int>(out var i))
        {
            value = i;
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"(^|\s)/[a-z]+")]
    private static partial Regex SlashCommandRegex();

    [GeneratedRegex(@"\[[^\]]+\]\([^)]*getting-started[^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownLinkToGettingStartedRegex();
}
