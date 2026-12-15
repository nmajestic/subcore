using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core;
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

/// <summary>Automated verifier and self-test suite for Subcore's 15-task RimWorld 1.7 modding evals.</summary>
public static partial class TaskVerifier
{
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
        var schemaOk = suite.SchemaVersion == 1 && suite.Tasks.Count == 15;
        checks.Add(new VerifierCheck(
            "tasks_json_schema",
            schemaOk,
            $"schema_version={suite.SchemaVersion}, count={suite.Tasks.Count}"));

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
        }

        checks.Add(new VerifierCheck(
            "prompts_natural",
            promptIssues.Count == 0,
            promptIssues.Count == 0 ? "All 15 prompts are natural." : string.Join("; ", promptIssues)));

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
            foreach (var repoName in new[] { "starter-csharp", "starter-harmony", "storyteller-pacing", "perf-antipattern" })
            {
                var src = Path.Combine(reposDir, repoName);
                var dst = Path.Combine(tmpRoot, $"standalone-{repoName}");
                CopyDirectory(src, dst);
                var buildRes = CheckDotnetBuild(dst, warnAsError: true);
                checks.Add(buildRes with { Name = $"standalone_build_{repoName}" });
            }

            foreach (var task in suite.Tasks)
            {
                var src = Path.Combine(repoRoot, task.StartingRepo);
                if (!Directory.Exists(src))
                {
                    checks.Add(new VerifierCheck($"repo_exists_{task.Id}", false, $"Missing {task.StartingRepo}"));
                    continue;
                }

                var dst = Path.Combine(tmpRoot, $"prefail-{task.Id}");
                CopyDirectory(src, dst);
                var res = VerifyTask(task.Id, dst);
                var preFailOk = !res.Passed;
                checks.Add(new VerifierCheck(
                    $"pre_fix_fails_{task.Id}",
                    preFailOk,
                    preFailOk
                        ? $"Correctly failed pre-fix ({task.StartingRepo})."
                        : $"ERROR: {task.Id} passed on unedited {task.StartingRepo}!"));
            }
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
                Directory.Delete(tmpRoot, recursive: true);
        }

        return new TaskVerificationResult("self-test", checks.All(c => c.Passed), checks);
    }

    internal static void CopyDirectory(string sourceDir, string destinationDir)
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
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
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

    private static string ReadAllCs(string workdir) =>
        string.Join('\n', IterFiles(workdir, ".cs").Select(File.ReadAllText));

    private static VerifierCheck CheckHarmony3PatchAll(string csText)
    {
        if (ParameterlessPatchAllRegex().IsMatch(csText))
            return new VerifierCheck("harmony3_patchall_assembly", false, "Found parameterless Harmony 2 PatchAll().");
        if (!ParameterizedPatchAllRegex().IsMatch(csText))
            return new VerifierCheck("harmony3_patchall_assembly", false, "No PatchAll(Assembly) call found.");
        return new VerifierCheck("harmony3_patchall_assembly", true, "Uses Harmony 3.0 PatchAll(Assembly).");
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
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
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
        var (parsed, _) = ParseAllXml(workdir);
        var foundFood = false;

        foreach (var (_, root) in parsed)
        {
            if (root.Name.LocalName != "Defs")
                continue;

            foreach (var td in root.Elements("ThingDef"))
            {
                var defName = td.Element("defName")?.Value.Trim() ?? string.Empty;
                if (defName.Length == 0 || defName == "StarterMod_Widget")
                    continue;

                var hasIngestible = td.Element("ingestible") is not null;
                var parent = td.Attribute("ParentName")?.Value ?? string.Empty;
                var hasNutrition = td.Element("statBases")?.Element("Nutrition") is not null
                    || td.Element("ingestible")?.Element("nutrition") is not null;
                if (hasIngestible
                    || parent.Contains("Meal", StringComparison.Ordinal)
                    || parent.Contains("Food", StringComparison.Ordinal)
                    || hasNutrition)
                {
                    foundFood = true;
                    break;
                }
            }

            if (foundFood)
                break;
        }

        checks.Add(new VerifierCheck(
            "food_thingdef_present",
            foundFood,
            foundFood ? "Found custom ingestible/meal ThingDef." : "No custom food/meal ThingDef found."));
        return checks;
    }

    private static List<VerifierCheck> Verify02BeginnerCheaperPatch(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir) };
        var (parsed, _) = ParseAllXml(workdir);
        var foundPatch = false;

        foreach (var (path, root) in parsed)
        {
            if (root.Name.LocalName != "Patch")
                continue;

            var raw = File.ReadAllText(path);
            if (raw.Contains("stool", StringComparison.OrdinalIgnoreCase)
                && raw.Contains("coststuffcount", StringComparison.OrdinalIgnoreCase))
            {
                foundPatch = true;
                break;
            }
        }

        checks.Add(new VerifierCheck(
            "stool_cost_patch_present",
            foundPatch,
            foundPatch ? "Found XML patch targeting Stool costStuffCount." : "No XML patch targeting Stool costStuffCount found."));
        return checks;
    }

    private static List<VerifierCheck> Verify03DefsConditionalPatch(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir) };
        var (parsed, _) = ParseAllXml(workdir);
        var foundPatch = false;

        foreach (var (path, root) in parsed)
        {
            if (root.Name.LocalName != "Patch")
                continue;

            var raw = File.ReadAllText(path);
            if (raw.Contains("MayRequire", StringComparison.Ordinal)
                && raw.Contains("Royalty", StringComparison.Ordinal)
                && raw.Contains("StarterMod_Widget", StringComparison.Ordinal)
                && raw.Contains("MarketValue", StringComparison.Ordinal))
            {
                foundPatch = true;
                break;
            }
        }

        checks.Add(new VerifierCheck(
            "royalty_mayrequire_patch",
            foundPatch,
            foundPatch
                ? "Found Royalty MayRequire patch on StarterMod_Widget MarketValue."
                : "Missing MayRequire Royalty patch targeting StarterMod_Widget MarketValue."));
        return checks;
    }

    private static List<VerifierCheck> Verify04DefsFixBroken(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAboutXml(workdir), CheckAllXmlWellFormed(workdir) };
        var (parsed, _) = ParseAllXml(workdir);
        var badTags = new List<string>();
        var validDefs = 0;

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
                if (!string.IsNullOrWhiteSpace(td.Element("defName")?.Value)
                    && !string.IsNullOrWhiteSpace(td.Element("label")?.Value)
                    && !string.IsNullOrWhiteSpace(td.Element("description")?.Value)
                    && td.Element("statBases") is not null)
                {
                    validDefs++;
                }
            }
        }

        checks.Add(new VerifierCheck(
            "no_broken_field_names",
            badTags.Count == 0,
            badTags.Count == 0 ? "No broken def field names." : $"Found broken tags: {string.Join(", ", badTags)}"));
        checks.Add(new VerifierCheck(
            "valid_thingdefs_present",
            validDefs >= 2,
            $"Found {validDefs} valid ThingDef(s)."));
        return checks;
    }

    private static List<VerifierCheck> Verify05CSharpThingComp(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir), CheckDotnetBuild(workdir) };
        var cs = ReadAllCs(workdir);
        var hasComp = cs.Contains(": ThingComp", StringComparison.Ordinal)
            && cs.Contains("CompTickRare", StringComparison.Ordinal)
            && cs.Contains("ExposeData", StringComparison.Ordinal)
            && cs.Contains("Scribe_Values.Look", StringComparison.Ordinal)
            && !CompTickOverrideRegex().IsMatch(cs);

        checks.Add(new VerifierCheck(
            "thingcomp_comp_tick_rare",
            hasComp,
            hasComp
                ? "ThingComp uses CompTickRare and ExposeData with Scribe_Values.Look."
                : "Missing ThingComp with CompTickRare + ExposeData (or still uses per-tick CompTick)."));

        var (parsed, _) = ParseAllXml(workdir);
        var attached = parsed
            .Where(p => p.Root.Name.LocalName == "Defs")
            .SelectMany(p => p.Root.Elements("ThingDef"))
            .Any(td => td.Element("comps")?.Elements("li").Any() == true);

        checks.Add(new VerifierCheck(
            "thingdef_attaches_comp",
            attached,
            attached ? "ThingDef attaches custom CompProperties in <comps>." : "No ThingDef with <comps> found."));
        return checks;
    }

    private static List<VerifierCheck> Verify06HarmonyPostfix(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var cs = ReadAllCs(workdir);
        checks.Add(CheckHarmony3PatchAll(cs));

        var hasPostfix = cs.Contains("[HarmonyPatch", StringComparison.Ordinal)
            && StaticPostfixRefIntRegex().IsMatch(cs)
            && (cs.Contains("HitPoints", StringComparison.Ordinal)
                || cs.Contains("get_HitPoints", StringComparison.Ordinal)
                || cs.Contains("MethodType.Getter", StringComparison.Ordinal));

        checks.Add(new VerifierCheck(
            "postfix_hitpoints_clamp",
            hasPostfix,
            hasPostfix
                ? "Found static Harmony Postfix with ref int __result."
                : "Missing static Postfix(ref int __result) clamping HitPoints."));
        return checks;
    }

    private static List<VerifierCheck> Verify07HarmonyTranspiler(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var cs = ReadAllCs(workdir);
        checks.Add(CheckHarmony3PatchAll(cs));

        var hasTranspiler = cs.Contains("[HarmonyPatch", StringComparison.Ordinal)
            && cs.Contains("Transpiler", StringComparison.Ordinal)
            && cs.Contains("CodeMatcher", StringComparison.Ordinal)
            && (cs.Contains(".IsValid", StringComparison.Ordinal)
                || cs.Contains(".ThrowIfInvalid", StringComparison.Ordinal)
                || cs.Contains(".Match", StringComparison.Ordinal));

        checks.Add(new VerifierCheck(
            "transpiler_codematcher",
            hasTranspiler,
            hasTranspiler ? "Found Harmony 3.0 Transpiler using CodeMatcher." : "Missing Transpiler using CodeMatcher."));
        return checks;
    }

    private static List<VerifierCheck> Verify08DebugBrokenMod(string workdir)
    {
        var checks = new List<VerifierCheck>
        {
            CheckAboutXml(workdir),
            CheckAllXmlWellFormed(workdir),
            CheckDotnetBuild(workdir),
        };
        var cs = ReadAllCs(workdir);
        checks.Add(CheckHarmony3PatchAll(cs));

        var sigOk = StaticPostfixRefIntRegex().IsMatch(cs)
            || (!cs.Contains("Postfix", StringComparison.Ordinal) && cs.Contains("[HarmonyPatch", StringComparison.Ordinal));

        checks.Add(new VerifierCheck(
            "harmony_patch_signature_valid",
            sigOk,
            sigOk ? "Harmony patch signature is static with ref __result." : "Broken Harmony patch signature remains."));
        return checks;
    }

    private static List<VerifierCheck> Verify09StorytellerScenario(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var scenariosDir = Path.Combine(workdir, "Scenarios");
        var yamlFiles = IterFiles(scenariosDir, ".yaml")
            .Concat(IterFiles(scenariosDir, ".yml"))
            .ToList();

        var validScenario = false;
        var detail = "No scenario YAML found under Scenarios/.";

        foreach (var yf in yamlFiles)
        {
            if (IsValidPacingScenario(yf))
            {
                validScenario = true;
                detail = $"Valid multi-seed 30-day scenario in {Path.GetFileName(yf)}.";
                break;
            }

            detail = $"{Path.GetFileName(yf)} missing required storyteller/multi-seed/30-day/assertions(1..20, log_errors=0).";
        }

        checks.Add(new VerifierCheck("scenario_yaml_valid", validScenario, detail));
        return checks;
    }

    private static bool IsValidPacingScenario(string path)
    {
        // Primary: validate using Subcore.Core's native ScenarioParser.
        try
        {
            var scenario = ScenarioParser.ParseFile(path);
            var seeds = scenario.ExpandSeeds();
            var daysOk = Math.Abs(scenario.RunDays - 30.0) < 0.01 || scenario.EffectiveRunTicks == 30 * ScenarioDefinition.TicksPerDay;
            var incidentAssertion = scenario.Assertions.FirstOrDefault(a =>
                a.Metric.Equals("incident_count", StringComparison.OrdinalIgnoreCase));
            var incidentOk = incidentAssertion is not null
                && (incidentAssertion.Min ?? 0) >= 1
                && (incidentAssertion.Max ?? 999) <= 20;
            var logErrAssertion = scenario.Assertions.FirstOrDefault(a =>
                a.Metric.Equals("log_errors", StringComparison.OrdinalIgnoreCase));
            var logErrOk = !scenario.AllowErrors
                || (logErrAssertion is not null && logErrAssertion.EqualTo == 0);

            if (string.Equals(scenario.Storyteller, "Eval_PacingStoryteller", StringComparison.Ordinal)
                && seeds.Count >= 2
                && daysOk
                && incidentOk
                && logErrOk)
            {
                return true;
            }
        }
        catch (SubcoreException)
        {
            // Fall through to legacy nested YAML check below.
        }

        // Fallback: accept nested `run: { days: 30 }` and `assertions: { incident_count: { min: 1, max: 20 }, log_errors: 0 }`.
        var text = File.ReadAllText(path);
        var hasStoryteller = Regex.IsMatch(text, @"(?m)^\s*storyteller:\s*['""]?Eval_PacingStoryteller['""]?\s*$");
        var hasDays = Regex.IsMatch(text, @"(?m)^\s*(?:run_days|days):\s*30(?:\.0+)?\s*$");
        var hasLogErrorsZero = Regex.IsMatch(text, @"(?m)^\s*log_errors:\s*0\s*$");
        var seedInline = Regex.Match(text, @"(?m)^\s*seeds:\s*\[([^\]]+)\]");
        var seedCount = seedInline.Success
            ? seedInline.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length
            : Regex.Matches(text, @"(?ms)seeds:\s*\n((?:\s*-\s*[^\n]+\n?)+)")
                .Cast<Match>()
                .Select(m => Regex.Matches(m.Groups[1].Value, @"(?m)^\s*-\s+\S+").Count)
                .FirstOrDefault();

        var minMatch = Regex.Match(text, @"(?m)^\s*min:\s*(\d+)\s*$");
        var maxMatch = Regex.Match(text, @"(?m)^\s*max:\s*(\d+)\s*$");
        var rangeOk = minMatch.Success && maxMatch.Success
            && int.TryParse(minMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minVal)
            && int.TryParse(maxMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxVal)
            && minVal >= 1 && maxVal <= 20;

        return hasStoryteller && seedCount >= 2 && hasDays && hasLogErrorsZero && rangeOk;
    }

    private static List<VerifierCheck> Verify10MigrateUpdate(string workdir)
    {
        var checks = new List<VerifierCheck>
        {
            CheckAboutXml(workdir, require17: true),
            CheckLoadFolders17(workdir),
            CheckAllXmlWellFormed(workdir),
            CheckDotnetBuild(workdir),
        };

        var dir17 = Path.Combine(workdir, "1.7");
        var has17Dir = Directory.Exists(dir17) && Directory.EnumerateFileSystemEntries(dir17).Any();
        checks.Add(new VerifierCheck(
            "folder_17_exists",
            has17Dir,
            has17Dir ? "1.7/ folder exists with content." : "Missing 1.7/ folder."));
        checks.Add(CheckHarmony3PatchAll(ReadAllCs(workdir)));
        return checks;
    }

    private static List<VerifierCheck> Verify11UiSettingsWindow(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckDotnetBuild(workdir) };
        var cs = ReadAllCs(workdir);
        var hasSettings = cs.Contains(": ModSettings", StringComparison.Ordinal)
            && cs.Contains("ExposeData", StringComparison.Ordinal)
            && cs.Contains("Scribe_Values.Look", StringComparison.Ordinal);
        var hasUi = cs.Contains(": Mod", StringComparison.Ordinal)
            && cs.Contains("DoSettingsWindowContents", StringComparison.Ordinal)
            && cs.Contains("Listing_Standard", StringComparison.Ordinal)
            && cs.Contains("CheckboxLabeled", StringComparison.Ordinal)
            && cs.Contains("Slider", StringComparison.Ordinal);

        checks.Add(new VerifierCheck(
            "mod_settings_class",
            hasSettings,
            hasSettings ? "ModSettings + ExposeData found." : "Missing ModSettings with ExposeData."));
        checks.Add(new VerifierCheck(
            "mod_settings_window_ui",
            hasUi,
            hasUi ? "DoSettingsWindowContents with Listing_Standard found." : "Missing Mod DoSettingsWindowContents UI."));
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
                if (root is not null && root.Name.LocalName == "LanguageData" && root.Elements().Any())
                {
                    keyedOk = true;
                    break;
                }
            }
            catch (XmlException)
            {
            }
        }

        var defInjOk = false;
        foreach (var df in defInjFiles)
        {
            try
            {
                var root = XDocument.Load(df).Root;
                if (root is not null
                    && root.Name.LocalName == "LanguageData"
                    && root.Elements().Any(e => e.Name.LocalName.EndsWith(".label", StringComparison.Ordinal)))
                {
                    defInjOk = true;
                    break;
                }
            }
            catch (XmlException)
            {
            }
        }

        checks.Add(new VerifierCheck(
            "keyed_xml_present",
            keyedOk,
            keyedOk ? "Found valid Languages/English/Keyed XML." : "Missing valid Languages/English/Keyed XML."));
        checks.Add(new VerifierCheck(
            "definjected_xml_present",
            defInjOk,
            defInjOk ? "Found valid Languages/English/DefInjected/ThingDef XML." : "Missing valid Languages/English/DefInjected/ThingDef XML."));
        return checks;
    }

    private static List<VerifierCheck> Verify13JobsDriver(string workdir)
    {
        var checks = new List<VerifierCheck> { CheckAllXmlWellFormed(workdir), CheckDotnetBuild(workdir) };
        var (parsed, _) = ParseAllXml(workdir);
        var hasJobDef = parsed
            .Where(p => p.Root.Name.LocalName == "Defs")
            .SelectMany(p => p.Root.Elements("JobDef"))
            .Any(jd => !string.IsNullOrWhiteSpace(jd.Element("defName")?.Value)
                && !string.IsNullOrWhiteSpace(jd.Element("driverClass")?.Value));

        var cs = ReadAllCs(workdir);
        var hasDriver = cs.Contains(": JobDriver", StringComparison.Ordinal)
            && cs.Contains("TryMakePreToilReservations", StringComparison.Ordinal)
            && cs.Contains("MakeNewToils", StringComparison.Ordinal)
            && cs.Contains("FailOn", StringComparison.Ordinal);

        checks.Add(new VerifierCheck(
            "jobdef_xml_present",
            hasJobDef,
            hasJobDef ? "Found JobDef XML with driverClass." : "Missing JobDef XML."));
        checks.Add(new VerifierCheck(
            "jobdriver_class_present",
            hasDriver,
            hasDriver ? "Found JobDriver with TryMakePreToilReservations, MakeNewToils, and FailOn." : "Missing JobDriver implementation."));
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

        var fmOk = false;
        var linksOk = false;
        if (filesOk)
        {
            var idxTxt = File.ReadAllText(indexMd);
            var gTxt = File.ReadAllText(guideMd);
            var m1 = FrontmatterRegex().Match(idxTxt);
            var m2 = FrontmatterRegex().Match(gTxt);
            if (m1.Success && m2.Success
                && m1.Groups[1].Value.Contains("title:", StringComparison.Ordinal)
                && m2.Groups[1].Value.Contains("title:", StringComparison.Ordinal)
                && m2.Groups[1].Value.Contains("description:", StringComparison.Ordinal))
            {
                fmOk = true;
            }

            if (idxTxt.Contains("getting-started", StringComparison.Ordinal))
                linksOk = true;
        }

        checks.Add(new VerifierCheck(
            "starlight_frontmatter_valid",
            fmOk,
            fmOk ? "Valid Starlight frontmatter." : "Missing or invalid Starlight YAML frontmatter."));
        checks.Add(new VerifierCheck(
            "starlight_links_valid",
            linksOk,
            linksOk ? "docs/index.md links to getting-started." : "docs/index.md does not link to getting-started."));
        return checks;
    }

    private static List<VerifierCheck> Verify15PerfAudit(string workdir)
    {
        var checks = new List<VerifierCheck>
        {
            CheckAllXmlWellFormed(workdir),
            CheckDotnetBuild(workdir, warnAsError: true),
        };
        var cs = ReadAllCs(workdir);
        var noPerTick = !CompTickOverrideRegex().IsMatch(cs);
        var usesRareOrInterval = cs.Contains("CompTickRare", StringComparison.Ordinal)
            || cs.Contains("IsHashIntervalTick", StringComparison.Ordinal);
        var noLinqToList = !cs.Contains(".Where(", StringComparison.Ordinal)
            || !cs.Contains(".ToList()", StringComparison.Ordinal);
        var perfOk = noPerTick && usesRareOrInterval && noLinqToList;

        checks.Add(new VerifierCheck(
            "no_per_tick_linq_alloc",
            perfOk,
            perfOk
                ? "Removed per-tick CompTick() and LINQ ToList() allocation."
                : "Still has CompTick() or per-tick LINQ .Where().ToList() allocation."));
        return checks;
    }

    [GeneratedRegex(@"(^|\s)/[a-z]+")]
    private static partial Regex SlashCommandRegex();

    [GeneratedRegex(@"\.PatchAll\s*\(\s*\)")]
    private static partial Regex ParameterlessPatchAllRegex();

    [GeneratedRegex(@"\.PatchAll\s*\([^)]+\)")]
    private static partial Regex ParameterizedPatchAllRegex();

    [GeneratedRegex(@"\boverride\s+void\s+CompTick\s*\(")]
    private static partial Regex CompTickOverrideRegex();

    [GeneratedRegex(@"static\s+void\s+Postfix\s*\([^)]*ref\s+int\s+__result")]
    private static partial Regex StaticPostfixRefIntRegex();

    [GeneratedRegex(@"^---\s*\r?\n(.*?)\r?\n---", RegexOptions.Singleline)]
    private static partial Regex FrontmatterRegex();
}
