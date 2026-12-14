using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Scenarios;

namespace Subcore.Tests;

[TestFixture]
public class ScenarioParserTests
{
    [Test]
    public void Parse_yaml_parses_full_rimworld_scenario_with_all_constructs()
    {
        const string yaml = """
            # Realistic RimWorld test scenario
            name: "Crashlanded Raid Survival"
            seed: 'rim-alpha' # inline comment
            repeat: 3
            map_size: 100
            storyteller: Cassandra
            difficulty: Rough
            mods: [Harmony, "Ludeon.RimWorld", 'Ludeon.RimWorld.Royalty']
            fast_mode: true
            storyteller_only_mode: false
            allow_errors: false
            max_wall_seconds: 180
            run:
              ticks: 12000
              days: 0.2

            setup:
              - type: spawn
                def: Steel
                count: 150
                x: 50
                z: 50
              - type: incident
                def: RaidEnemy
                points: 500
                forced: true
              - type: time
                speed: 3
                paused: false
              - type: pawn
                action: damage
                target: Colonist_1
                amount: 12
                damage_def: Cut
              - type: dev_action
                name: HealAll
              - type: save_and_reload
                save_name: mid-raid

            assertions:
              - metric: colonists
                between: [2, 5]
                label: "Colonists survived"
              - metric: wealth
                min: 1000
                max: 50000
              - metric: incident_count
                target: RaidEnemy
                equals: 1
              - metric: log_errors
                equal_to: 0
              - metric: program_state
                string_equals: Playing
              - metric: def_field
                target: ThingDef.Steel.label
                contains: steel
            """;

        var def = ScenarioParser.Parse(yaml, "/tmp/raid_survival.yaml");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(def.Name, Is.EqualTo("Crashlanded Raid Survival"));
            Assert.That(def.SourcePath, Is.EqualTo("/tmp/raid_survival.yaml"));
            Assert.That(def.Seed, Is.EqualTo("rim-alpha"));
            Assert.That(def.Repeat, Is.EqualTo(3));
            Assert.That(def.MapSize, Is.EqualTo(100));
            Assert.That(def.Storyteller, Is.EqualTo("Cassandra"));
            Assert.That(def.Difficulty, Is.EqualTo("Rough"));
            Assert.That(def.Mods, Is.EqualTo(new[] { "Harmony", "Ludeon.RimWorld", "Ludeon.RimWorld.Royalty" }));
            Assert.That(def.FastMode, Is.True);
            Assert.That(def.StorytellerOnlyMode, Is.False);
            Assert.That(def.AllowErrors, Is.False);
            Assert.That(def.MaxWallSeconds, Is.EqualTo(180));
            Assert.That(def.RunTicks, Is.EqualTo(12000));
            Assert.That(def.RunDays, Is.EqualTo(0.2).Within(1e-9));
            Assert.That(def.EffectiveRunTicks, Is.EqualTo(12000));

            Assert.That(def.Setup, Has.Count.EqualTo(6));
            Assert.That(def.Setup[0].Type, Is.EqualTo("spawn"));
            Assert.That(def.Setup[0].Params["def"], Is.EqualTo("Steel"));
            Assert.That(def.Setup[0].Params["count"], Is.EqualTo("150"));
            Assert.That(def.Setup[1].Type, Is.EqualTo("incident"));
            Assert.That(def.Setup[2].Type, Is.EqualTo("time"));
            Assert.That(def.Setup[3].Type, Is.EqualTo("pawn"));
            Assert.That(def.Setup[3].Params["action"], Is.EqualTo("damage"));
            Assert.That(def.Setup[4].Type, Is.EqualTo("dev_action"));
            Assert.That(def.Setup[5].Type, Is.EqualTo("save_and_reload"));

            Assert.That(def.Assertions, Has.Count.EqualTo(6));
            Assert.That(def.Assertions[0].Metric, Is.EqualTo("colonists"));
            Assert.That(def.Assertions[0].Min, Is.EqualTo(2));
            Assert.That(def.Assertions[0].Max, Is.EqualTo(5));
            Assert.That(def.Assertions[0].Label, Is.EqualTo("Colonists survived"));
            Assert.That(def.Assertions[2].EqualTo, Is.EqualTo(1));
            Assert.That(def.Assertions[3].EqualTo, Is.EqualTo(0));
            Assert.That(def.Assertions[4].StringEquals, Is.EqualTo("Playing"));
            Assert.That(def.Assertions[5].Contains, Is.EqualTo("steel"));
        }
    }

    [Test]
    public void Parse_yaml_supports_block_lists_and_defaults()
    {
        const string yaml = """
            mods:
              - Core
              - Royalty
            run:
              days: 1.5
            """;

        var def = ScenarioParser.Parse(yaml);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(def.Name, Is.EqualTo("unnamed-scenario"));
            Assert.That(def.Seed, Is.EqualTo("subcore-seed-1"));
            Assert.That(def.Repeat, Is.EqualTo(1));
            Assert.That(def.MapSize, Is.EqualTo(75));
            Assert.That(def.FastMode, Is.True);
            Assert.That(def.AllowErrors, Is.False);
            Assert.That(def.MaxWallSeconds, Is.EqualTo(300));
            Assert.That(def.Mods, Is.EqualTo(new[] { "Core", "Royalty" }));
            Assert.That(def.EffectiveRunTicks, Is.EqualTo(90_000));
        }
    }

    [Test]
    public void Parse_json_parses_scenario_with_equals_and_between()
    {
        const string json = """
            {
              "name": "Json Smoke",
              "seeds": ["s1", "s2"],
              "run": { "days": 2 },
              "setup": [
                { "type": "SPAWN", "def": "MealSurvivalPack", "count": 20 }
              ],
              "assertions": [
                { "metric": "colonists", "equals": 3 },
                { "metric": "tps_mean", "between": [30, 120] },
                { "metric": "program_state", "string_equals": "Playing" }
              ]
            }
            """;

        var def = ScenarioParser.Parse(json);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(def.Name, Is.EqualTo("Json Smoke"));
            Assert.That(def.ExpandSeeds(), Is.EqualTo(new[] { "s1", "s2" }));
            Assert.That(def.EffectiveRunTicks, Is.EqualTo(120_000));
            Assert.That(def.Setup[0].Type, Is.EqualTo("spawn"));
            Assert.That(def.Setup[0].Params["count"], Is.EqualTo("20"));
            Assert.That(def.Assertions[0].EqualTo, Is.EqualTo(3));
            Assert.That(def.Assertions[1].Min, Is.EqualTo(30));
            Assert.That(def.Assertions[1].Max, Is.EqualTo(120));
            Assert.That(def.Assertions[2].StringEquals, Is.EqualTo("Playing"));
        }
    }

    [Test]
    public void ExpandSeeds_handles_single_repeat_and_explicit_list()
    {
        var single = ScenarioParser.Parse("seed: alpha\nrepeat: 1");
        var repeated = ScenarioParser.Parse("seed: alpha\nrepeat: 3");
        var explicitSeeds = ScenarioParser.Parse("seed: alpha\nrepeat: 3\nseeds: [x, y]");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(single.ExpandSeeds(), Is.EqualTo(new[] { "alpha" }));
            Assert.That(repeated.ExpandSeeds(), Is.EqualTo(new[] { "alpha", "alpha-2", "alpha-3" }));
            Assert.That(explicitSeeds.ExpandSeeds(), Is.EqualTo(new[] { "x", "y" }));
        }
    }

    [Test]
    public void ParseFile_uses_filename_for_default_name_and_reads_disk()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"subcore-scenario-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "colony_boot.yaml");
            File.WriteAllText(filePath, "seed: boot-1\nrun:\n  ticks: 600\n");

            var def = ScenarioParser.ParseFile(filePath);

            Assert.That(def.Name, Is.EqualTo("colony_boot"));
            Assert.That(def.SourcePath, Is.EqualTo(filePath));
            Assert.That(def.EffectiveRunTicks, Is.EqualTo(600));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void Parse_rejects_malformed_yaml_with_line_numbers()
    {
        const string tabYaml = "name: ok\n\tseed: bad\n";
        var exTab = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(tabYaml));
        Assert.That(exTab!.Message, Does.Contain("2"));

        const string missingColon = "name: ok\nbad_line_without_colon\n";
        var exColon = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(missingColon));
        Assert.That(exColon!.Message, Does.Contain("2"));

        const string unterminatedQuote = "name: \"unterminated\nseed: s1\n";
        var exQuote = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(unterminatedQuote));
        Assert.That(exQuote!.Message, Does.Contain("1"));

        const string unclosedList = "mods: [Core, Royalty\n";
        var exList = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(unclosedList));
        Assert.That(exList!.Message, Does.Contain("1"));
    }

    [Test]
    public void Parse_rejects_unknown_step_type_and_unknown_metric_with_line_numbers()
    {
        const string badStep = """
            name: bad-step
            setup:
              - type: teleport_all
                x: 10
            """;
        var exStep = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(badStep));
        Assert.That(exStep!.Message, Does.Contain("3").And.Contain("teleport_all"));

        const string badMetric = """
            name: bad-metric
            assertions:
              - metric: mood_average
                min: 0.5
            """;
        var exMetric = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(badMetric));
        Assert.That(exMetric!.Message, Does.Contain("3").And.Contain("mood_average"));
    }

    [Test]
    public void Evaluate_evaluates_all_metrics_and_implicit_log_errors()
    {
        const string yaml = """
            name: full-eval
            assertions:
              - metric: colonists
                equals: 3
              - metric: pawns
                target: hostiles
                max: 2
              - metric: things
                target: Steel
                min: 100
              - metric: wealth
                between: [5000, 15000]
              - metric: incident_count
                target: RaidEnemy
                equals: 1
              - metric: def_field
                target: ThingDef.Steel.BaseMarketValue
                equals: 1.9
              - metric: def_field
                target: ThingDef.Steel.label
                contains: steel
              - metric: tps_min
                min: 30
              - metric: tps_mean
                min: 55
              - metric: ticks_elapsed
                equals: 60000
              - metric: days_elapsed
                equals: 1
              - metric: program_state
                string_equals: Playing
            """;

        var scenario = ScenarioParser.Parse(yaml);
        var snapshot = CreateSnapshot(logErrors: 1);

        var results = ScenarioAssertionEvaluator.Evaluate(scenario, snapshot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(results, Has.Count.EqualTo(13));
            Assert.That(results.Take(12).All(r => r.Passed), Is.True);
            Assert.That(results[12].Metric, Is.EqualTo("log_errors"));
            Assert.That(results[12].Passed, Is.False);
        }
    }

    [Test]
    public void Evaluate_skips_implicit_log_errors_when_allowed_or_explicit()
    {
        var allowed = ScenarioParser.Parse("allow_errors: true\nassertions:\n  - metric: colonists\n    min: 1\n");
        var explicitErr = ScenarioParser.Parse("assertions:\n  - metric: log_errors\n    max: 2\n");
        var snapshot = CreateSnapshot(logErrors: 1);

        var allowedResults = ScenarioAssertionEvaluator.Evaluate(allowed, snapshot);
        var explicitResults = ScenarioAssertionEvaluator.Evaluate(explicitErr, snapshot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(allowedResults, Has.Count.EqualTo(1));
            Assert.That(allowedResults[0].Passed, Is.True);

            Assert.That(explicitResults, Has.Count.EqualTo(1));
            Assert.That(explicitResults[0].Metric, Is.EqualTo("log_errors"));
            Assert.That(explicitResults[0].Passed, Is.True);
        }
    }

    [Test]
    public void FormatReport_outputs_concise_summary_with_key_numbers_and_failures()
    {
        var failedAssertion = new ScenarioAssertionResult(
            Passed: false,
            Metric: "colonists",
            Target: null,
            Expected: "== 3",
            Actual: "2",
            Label: "Colonist count",
            Summary: "FAIL colonists [Colonist count]: expected == 3, got 2");

        var passSeed = new ScenarioSeedResult(
            Seed: "s1",
            Passed: true,
            WallSeconds: 4.25,
            TicksElapsed: 60000,
            DaysElapsed: 1.0,
            MeanTps: 60.0,
            LogErrors: 0,
            Assertions: [],
            KeyNumbers: new Dictionary<string, object?> { ["wealth"] = 12000 },
            Error: null);

        var failSeed = new ScenarioSeedResult(
            Seed: "s2",
            Passed: false,
            WallSeconds: 5.5,
            TicksElapsed: 60000,
            DaysElapsed: 1.0,
            MeanTps: 58.2,
            LogErrors: 0,
            Assertions: [failedAssertion],
            KeyNumbers: new Dictionary<string, object?> { ["wealth"] = 9000 },
            Error: null);

        var report = new ScenarioRunReport(
            Ok: false,
            ScenarioName: "raid-test",
            SourcePath: "Scenarios/raid-test.yaml",
            TotalWallSeconds: 9.75,
            SeedsRun: 2,
            SeedsPassed: 1,
            SeedsFailed: 1,
            Runs: [passSeed, failSeed],
            Error: null);

        var text = ScenarioAssertionEvaluator.FormatReport(report);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(text, Does.Contain("[FAIL] raid-test: 1/2 seeds passed (9.75s)"));
            Assert.That(text, Does.Contain("[PASS] seed=s1"));
            Assert.That(text, Does.Contain("wealth=12000"));
            Assert.That(text, Does.Contain("[FAIL] seed=s2"));
            Assert.That(text, Does.Contain("FAIL colonists [Colonist count]: expected == 3, got 2"));
        }
    }

    private static ScenarioGameSnapshot CreateSnapshot(int logErrors = 0) =>
        new(
            Seed: "rim-alpha",
            ProgramState: "Playing",
            TicksElapsed: 60_000,
            DaysElapsed: 1.0,
            ColonistCount: 3,
            Wealth: 12_345.0,
            MeanTps: 59.8,
            MinTps: 45.0,
            LogErrorCount: logErrors,
            LogWarningCount: 0,
            PawnCountsByFilter: new Dictionary<string, int>
            {
                ["colonists"] = 3,
                ["hostiles"] = 1
            },
            ThingCountsByDef: new Dictionary<string, int>
            {
                ["Steel"] = 250
            },
            IncidentCountsByDef: new Dictionary<string, int>
            {
                ["RaidEnemy"] = 1
            },
            DefFieldValues: new Dictionary<string, string>
            {
                ["ThingDef.Steel.BaseMarketValue"] = "1.9",
                ["ThingDef.Steel.label"] = "steel"
            },
            RecentErrors: logErrors > 0 ? ["NullReferenceException in TestPatch"] : []);
}
