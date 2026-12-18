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
        Assert.That(exList!.Message, Does.Contain("2"));
    }

    [Test]
    public void Parse_rejects_case_insensitive_duplicate_keys_at_every_mapping_level()
    {
        const string dupTop = "seed: alpha\nSEED: beta\n";
        var exTop = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(dupTop));
        Assert.That(exTop!.Message, Does.Contain("2").And.Contain("Duplicate key"));

        const string dupRun = """
            run:
              ticks: 100
              TICKS: 200
            """;
        var exRun = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(dupRun));
        Assert.That(exRun!.Message, Does.Contain("3").And.Contain("Duplicate key"));

        const string dupStep = """
            setup:
              - type: spawn
                def: Steel
                DEF: WoodLog
            """;
        var exStep = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(dupStep));
        Assert.That(exStep!.Message, Does.Contain("4").And.Contain("Duplicate key"));

        const string dupAssertion = """
            assertions:
              - metric: colonists
                min: 1
                MIN: 2
            """;
        var exAssertion = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(dupAssertion));
        Assert.That(exAssertion!.Message, Does.Contain("4").And.Contain("Duplicate key"));

        const string dupJson = """{ "seed": "a", "SEED": "b" }""";
        var exJson = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(dupJson));
        Assert.That(exJson!.Message, Does.Contain("Duplicate key"));
    }

    [Test]
    public void Parse_rejects_quoted_numbers_and_booleans_and_yaml11_quirks()
    {
        var cases = new[]
        {
            ("repeat: \"3\"\n", "integer"),
            ("repeat: '3'\n", "integer"),
            ("map_size: \"100\"\n", "integer"),
            ("run_days: \"1.5\"\n", "number"),
            ("run:\n  ticks: \"600\"\n", "integer"),
            ("run:\n  days: '0.5'\n", "number"),
            ("fast_mode: \"true\"\n", "boolean"),
            ("allow_errors: 'false'\n", "boolean"),
            ("storyteller_only_mode: \"true\"\n", "boolean"),
            ("fast_mode: yes\n", "boolean"),
            ("assertions:\n  - metric: colonists\n    min: \"1\"\n", "number"),
            ("assertions:\n  - metric: colonists\n    between: [\"1\", 5]\n", "number"),
        };

        foreach (var (yaml, expectedToken) in cases)
        {
            var ex = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(yaml), $"Expected failure for:\n{yaml}");
            Assert.That(ex!.Message, Does.Contain(expectedToken), $"Unexpected error for:\n{yaml}");
        }

        // Ensure YAML 1.1 octal quirks do NOT apply (010 is decimal 10, not octal 8).
        var leadingZero = ScenarioParser.Parse("repeat: 010\n");
        Assert.That(leadingZero.Repeat, Is.EqualTo(10));
    }

    [Test]
    public void Parse_rejects_nan_and_infinity_numbers()
    {
        var cases = new[]
        {
            "run_days: NaN\n",
            "run_days: Infinity\n",
            "run_days: -Infinity\n",
            "run_days: .nan\n",
            "run_days: .inf\n",
            "run_days: -.inf\n",
            "run_days: 1e400\n",
            "run:\n  days: NaN\n",
            "assertions:\n  - metric: wealth\n    min: NaN\n",
            "assertions:\n  - metric: wealth\n    max: Infinity\n",
            "assertions:\n  - metric: wealth\n    between: [-Infinity, 10]\n",
        };

        foreach (var yaml in cases)
        {
            var ex = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(yaml), $"Expected failure for:\n{yaml}");
            Assert.That(ex!.Message, Does.Contain("number"), $"Unexpected error for:\n{yaml}");
        }
    }

    [Test]
    public void Parse_accepts_leading_utf8_bom_for_yaml_and_json()
    {
        var yamlDef = ScenarioParser.Parse("\uFEFFname: bom-yaml\nseed: s1\nrepeat: 2\n");
        var jsonDef = ScenarioParser.Parse("\uFEFF{\"name\": \"bom-json\", \"seed\": \"s2\", \"repeat\": 2}");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(yamlDef.Name, Is.EqualTo("bom-yaml"));
            Assert.That(yamlDef.Seed, Is.EqualTo("s1"));
            Assert.That(yamlDef.Repeat, Is.EqualTo(2));

            Assert.That(jsonDef.Name, Is.EqualTo("bom-json"));
            Assert.That(jsonDef.Seed, Is.EqualTo("s2"));
            Assert.That(jsonDef.Repeat, Is.EqualTo(2));
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"subcore-bom-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "bom.yaml");
            File.WriteAllText(
                filePath,
                "name: bom-file\nseed: s3\n",
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var fileDef = ScenarioParser.ParseFile(filePath);
            Assert.That(fileDef.Name, Is.EqualTo("bom-file"));
            Assert.That(fileDef.Seed, Is.EqualTo("s3"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void Parse_handles_yaml_nulls_matching_json_and_preserves_quoted_null_strings()
    {
        // Nullable string fields: plain null / ~ / empty -> null; step params -> ""
        const string nullableYaml = """
            name: null-handling
            storyteller: null
            difficulty: ~
            setup:
              - type: spawn
                def: Steel
                stuff: null
                quality: ~
                faction:
            assertions:
              - metric: colonists
                min: 1
                target: null
                label: ~
              - metric: colonists
                min: 1
                target:
                label:
            """;

        var nullableDef = ScenarioParser.Parse(nullableYaml);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(nullableDef.Storyteller, Is.Null);
            Assert.That(nullableDef.Difficulty, Is.Null);
            Assert.That(nullableDef.Setup[0].Params["stuff"], Is.EqualTo(string.Empty));
            Assert.That(nullableDef.Setup[0].Params["quality"], Is.EqualTo(string.Empty));
            Assert.That(nullableDef.Setup[0].Params["faction"], Is.EqualTo(string.Empty));
            Assert.That(nullableDef.Assertions[0].Target, Is.Null);
            Assert.That(nullableDef.Assertions[0].Label, Is.Null);
            Assert.That(nullableDef.Assertions[1].Target, Is.Null);
            Assert.That(nullableDef.Assertions[1].Label, Is.Null);
        }

        // Quoted "null" and "~" remain literal strings everywhere.
        const string quotedNullYaml = """
            name: "null"
            seed: '~'
            storyteller: "null"
            difficulty: "~"
            mods: ["null", '~']
            setup:
              - type: spawn
                def: "null"
            assertions:
              - metric: program_state
                string_equals: "null"
                target: "null"
                label: "~"
            """;

        var quotedDef = ScenarioParser.Parse(quotedNullYaml);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(quotedDef.Name, Is.EqualTo("null"));
            Assert.That(quotedDef.Seed, Is.EqualTo("~"));
            Assert.That(quotedDef.Storyteller, Is.EqualTo("null"));
            Assert.That(quotedDef.Difficulty, Is.EqualTo("~"));
            Assert.That(quotedDef.Mods, Is.EqualTo(new[] { "null", "~" }));
            Assert.That(quotedDef.Setup[0].Params["def"], Is.EqualTo("null"));
            Assert.That(quotedDef.Assertions[0].StringEquals, Is.EqualTo("null"));
            Assert.That(quotedDef.Assertions[0].Target, Is.EqualTo("null"));
            Assert.That(quotedDef.Assertions[0].Label, Is.EqualTo("~"));
        }

        // Non-nullable string fields reject plain null, ~, and empty (same as ParseJson on JSON null).
        var rejectedCases = new[]
        {
            "name: null\n",
            "name: ~\n",
            "name:\n",
            "seed: null\n",
            "seed: ~\n",
            "seed:\n",
            "mods: [Core, null]\n",
            "mods:\n  - ~\n",
            "setup:\n  - type: null\n",
            "setup:\n  - type:\n",
            "assertions:\n  - metric: null\n    min: 1\n",
            "assertions:\n  - metric: program_state\n    string_equals: null\n",
            "assertions:\n  - metric: def_field\n    target: ThingDef.Steel.label\n    contains: ~\n",
        };

        foreach (var yaml in rejectedCases)
        {
            Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(yaml), $"Expected rejection for:\n{yaml}");
        }
    }

    [Test]
    public void Parse_reports_the_line_of_an_unknown_alias()
    {
        var ex = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("name: test\nseed: 1\nmods: *missing\n"));
        Assert.That(ex!.Message, Does.StartWith("Line 3:").And.Contain("*missing"));
    }

    [Test]
    public void Parse_rejects_alias_cycles_and_bounds_billion_laughs_expansion()
    {
        const string selfAliasList = "mods: &a [*a]\n";
        var exListCycle = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(selfAliasList));
        Assert.That(exListCycle!.Message, Does.Contain("Cyclic"));

        const string selfAliasMap = "run: &a\n  ticks: *a\n";
        var exMapCycle = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(selfAliasMap));
        Assert.That(exMapCycle!.Message, Does.Contain("Cyclic"));

        const string selfMerge = """
            setup:
              - &a
                type: spawn
                <<: *a
            """;
        var exMergeCycle = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(selfMerge));
        Assert.That(exMergeCycle!.Message, Does.Contain("Cyclic"));

        const string cyclicKey = "? &a [*a]\n: 1\n";
        Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(cyclicKey));

        // Exponential alias DAG ("billion laughs")
        const string billionLaughsAlias = """
            setup:
              - &a [x, x, x, x]
              - &b [*a, *a, *a, *a]
              - &c [*b, *b, *b, *b]
              - &d [*c, *c, *c, *c]
              - &e [*d, *d, *d, *d]
              - &f [*e, *e, *e, *e]
              - &g [*f, *f, *f, *f]
              - &h [*g, *g, *g, *g]
            """;
        var exLaughs = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(billionLaughsAlias));
        Assert.That(exLaughs!.Message, Does.Contain("limit"));

        // Exponential merge-key expansion
        const string billionLaughsMerge = """
            setup:
              - &a { k1: 1, k2: 2, k3: 3, k4: 4 }
              - &b { <<: [*a, *a, *a, *a] }
              - &c { <<: [*b, *b, *b, *b] }
              - &d { <<: [*c, *c, *c, *c] }
              - &e { <<: [*d, *d, *d, *d] }
              - &f { <<: [*e, *e, *e, *e] }
              - &g { <<: [*f, *f, *f, *f] }
              - &h { <<: [*g, *g, *g, *g] }
            """;
        var exMergeLaughs = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(billionLaughsMerge));
        Assert.That(exMergeLaughs!.Message, Does.Contain("limit"));
    }

    [Test]
    public void Parse_yaml_supports_standard_yaml_features()
    {
        const string yaml = """
            ---
            name: Bob's colony # Bob's comment with 'apostrophes'
            seed: >-
              multi-line
              folded-seed
            storyteller: |-
              Cassandra
            run: { ticks: 1200, days: 0.5 }
            setup:
              - &base_spawn
                type: spawn
                def: Steel
                count: 50
              - *base_spawn
              - <<: *base_spawn
                count: 100
              - count: 200
                <<: *base_spawn
              - { type: time, speed: 3, paused: false }
            assertions:
              - &base_assert { metric: colonists, between: [2, 5], label: "base" }
              - <<: *base_assert
                label: "overridden"
            ...
            """;

        var def = ScenarioParser.Parse(yaml);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(def.Name, Is.EqualTo("Bob's colony"));
            Assert.That(def.Seed, Is.EqualTo("multi-line folded-seed"));
            Assert.That(def.Storyteller, Is.EqualTo("Cassandra"));
            Assert.That(def.RunTicks, Is.EqualTo(1200));
            Assert.That(def.RunDays, Is.EqualTo(0.5).Within(1e-9));

            Assert.That(def.Setup, Has.Count.EqualTo(5));
            Assert.That(def.Setup[0].Params["count"], Is.EqualTo("50"));
            Assert.That(def.Setup[1].Params["def"], Is.EqualTo("Steel"));
            Assert.That(def.Setup[1].Params["count"], Is.EqualTo("50"));
            Assert.That(def.Setup[2].Params["def"], Is.EqualTo("Steel"));
            Assert.That(def.Setup[2].Params["count"], Is.EqualTo("100"));
            Assert.That(def.Setup[3].Params["def"], Is.EqualTo("Steel"));
            Assert.That(def.Setup[3].Params["count"], Is.EqualTo("200"));
            Assert.That(def.Setup[4].Type, Is.EqualTo("time"));
            Assert.That(def.Setup[4].Params["speed"], Is.EqualTo("3"));

            Assert.That(def.Assertions, Has.Count.EqualTo(2));
            Assert.That(def.Assertions[0].Label, Is.EqualTo("base"));
            Assert.That(def.Assertions[1].Min, Is.EqualTo(2));
            Assert.That(def.Assertions[1].Max, Is.EqualTo(5));
            Assert.That(def.Assertions[1].Label, Is.EqualTo("overridden"));
        }
    }

    [Test]
    public void Parse_yaml_supports_apostrophes_block_literal_scalar_and_multi_merge()
    {
        var simple = ScenarioParser.Parse("name: Bob's colony\n");
        Assert.That(simple.Name, Is.EqualTo("Bob's colony"));

        const string literal = "name: |\n  Line 1\n  Line 2\n";
        var literalDef = ScenarioParser.Parse(literal);
        Assert.That(literalDef.Name, Is.EqualTo("Line 1\nLine 2\n"));

        const string multiMerge = """
            setup:
              - &first
                type: spawn
                count: 50
              - &second
                type: spawn
                def: Steel
                count: 75
              - <<: [*first, *second]
                x: 10
            """;
        var mergeDef = ScenarioParser.Parse(multiMerge);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mergeDef.Setup, Has.Count.EqualTo(3));
            Assert.That(mergeDef.Setup[2].Type, Is.EqualTo("spawn"));
            Assert.That(mergeDef.Setup[2].Params["def"], Is.EqualTo("Steel"));
            Assert.That(mergeDef.Setup[2].Params["count"], Is.EqualTo("50"));
            Assert.That(mergeDef.Setup[2].Params["x"], Is.EqualTo("10"));
        }
    }

    [Test]
    public void Parse_yaml_rejects_previously_misread_invalid_inputs()
    {
        var exNestedList = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("mods: [Core, [Royalty]]\n"));
        Assert.That(exNestedList!.Message, Does.Contain("'mods' must be a scalar string."));

        var exAdjacentQuotes = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("name: \"foo\" \"bar\"\n"));
        Assert.That(exAdjacentQuotes!.Message, Does.Contain("1"));

        var exExactDup = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("seed: a\nseed: b\n"));
        Assert.That(exExactDup!.Message, Does.Contain("2").And.Contain("Duplicate key"));

        const string multiDoc = "---\nname: first\n---\nname: second\n";
        var exMultiDoc = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse(multiDoc));
        Assert.That(exMultiDoc!.Message, Does.Contain("single document"));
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

        const string draftScenario = """
            name: draft-pawn
            setup:
              - type: pawn
                action: draft
                target: Colonist_1
              - type: pawn
                action: undraft
                target: Colonist_1
            """;
        var parsedDraft = ScenarioParser.Parse(draftScenario);
        Assert.That(parsedDraft.Setup.Select(s => s.Params["action"]), Is.EqualTo(new[] { "draft", "undraft" }));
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

    [Test]
    public void Parse_json_and_yaml_produce_equivalent_definitions_and_enforce_type_edge_cases()
    {
        const string yaml = """
            name: "Parity Test"
            seed: "null"
            repeat: 2
            map_size: 100
            storyteller: null
            difficulty: "Rough"
            mods: [Core, "null"]
            fast_mode: false
            storyteller_only_mode: true
            allow_errors: true
            max_wall_seconds: 120
            run:
              ticks: 3000
              days: 0.05
            setup:
              - type: spawn
                def: Steel
                count: 50
                forced: true
                stuff: null
                faction: "null"
                quality: ""
            assertions:
              - metric: colonists
                between: [2, 5]
                target: null
                label: "Colonist range"
              - metric: program_state
                string_equals: "Playing"
            """;

        const string json = """
            {
              "name": "Parity Test",
              "seed": "null",
              "repeat": 2,
              "map_size": 100,
              "storyteller": null,
              "difficulty": "Rough",
              "mods": ["Core", "null"],
              "fast_mode": false,
              "storyteller_only_mode": true,
              "allow_errors": true,
              "max_wall_seconds": 120,
              "run": { "ticks": 3000, "days": 0.05 },
              "setup": [
                {
                  "type": "spawn",
                  "def": "Steel",
                  "count": 50,
                  "forced": true,
                  "stuff": null,
                  "faction": "null",
                  "quality": ""
                }
              ],
              "assertions": [
                {
                  "metric": "colonists",
                  "between": [2, 5],
                  "target": null,
                  "label": "Colonist range"
                },
                {
                  "metric": "program_state",
                  "string_equals": "Playing"
                }
              ]
            }
            """;

        var yamlDef = ScenarioParser.Parse(yaml);
        var jsonDef = ScenarioParser.Parse(json);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(jsonDef.Name, Is.EqualTo(yamlDef.Name));
            Assert.That(jsonDef.Seed, Is.EqualTo(yamlDef.Seed));
            Assert.That(jsonDef.Repeat, Is.EqualTo(yamlDef.Repeat));
            Assert.That(jsonDef.MapSize, Is.EqualTo(yamlDef.MapSize));
            Assert.That(jsonDef.Storyteller, Is.EqualTo(yamlDef.Storyteller));
            Assert.That(jsonDef.Difficulty, Is.EqualTo(yamlDef.Difficulty));
            Assert.That(jsonDef.Mods, Is.EqualTo(yamlDef.Mods));
            Assert.That(jsonDef.FastMode, Is.EqualTo(yamlDef.FastMode));
            Assert.That(jsonDef.StorytellerOnlyMode, Is.EqualTo(yamlDef.StorytellerOnlyMode));
            Assert.That(jsonDef.AllowErrors, Is.EqualTo(yamlDef.AllowErrors));
            Assert.That(jsonDef.MaxWallSeconds, Is.EqualTo(yamlDef.MaxWallSeconds));
            Assert.That(jsonDef.RunTicks, Is.EqualTo(yamlDef.RunTicks));
            Assert.That(jsonDef.RunDays, Is.EqualTo(yamlDef.RunDays).Within(1e-9));
            Assert.That(jsonDef.EffectiveRunTicks, Is.EqualTo(yamlDef.EffectiveRunTicks));

            Assert.That(jsonDef.Setup, Has.Count.EqualTo(yamlDef.Setup.Count));
            Assert.That(jsonDef.Setup[0].Type, Is.EqualTo(yamlDef.Setup[0].Type));
            Assert.That(jsonDef.Setup[0].Line, Is.EqualTo(1));
            Assert.That(jsonDef.Setup[0].Params, Is.EquivalentTo(yamlDef.Setup[0].Params));

            Assert.That(jsonDef.Assertions, Has.Count.EqualTo(yamlDef.Assertions.Count));
            Assert.That(jsonDef.Assertions[0].Line, Is.EqualTo(1));
            Assert.That(jsonDef.Assertions[0].Metric, Is.EqualTo(yamlDef.Assertions[0].Metric));
            Assert.That(jsonDef.Assertions[0].Min, Is.EqualTo(yamlDef.Assertions[0].Min));
            Assert.That(jsonDef.Assertions[0].Max, Is.EqualTo(yamlDef.Assertions[0].Max));
            Assert.That(jsonDef.Assertions[0].Target, Is.EqualTo(yamlDef.Assertions[0].Target));
            Assert.That(jsonDef.Assertions[0].Label, Is.EqualTo(yamlDef.Assertions[0].Label));
            Assert.That(jsonDef.Assertions[1].StringEquals, Is.EqualTo(yamlDef.Assertions[1].StringEquals));

            var exNumName = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "name": 123 }"""));
            Assert.That(exNumName!.Message, Does.StartWith("Line 1:").And.Contain("'name'"));

            var exBoolSeed = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "seed": true }"""));
            Assert.That(exBoolSeed!.Message, Does.StartWith("Line 1:").And.Contain("'seed'"));

            var exNullName = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "name": null }"""));
            Assert.That(exNullName!.Message, Does.StartWith("Line 1:").And.Contain("'name'"));

            var exQuotedRepeat = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "repeat": "2" }"""));
            Assert.That(exQuotedRepeat!.Message, Does.StartWith("Line 1:").And.Contain("integer"));

            var exQuotedBool = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "fast_mode": "true" }"""));
            Assert.That(exQuotedBool!.Message, Does.StartWith("Line 1:").And.Contain("boolean"));

            var exNullSetup = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "setup": null }"""));
            Assert.That(exNullSetup!.Message, Does.StartWith("Line 1:").And.Contain("'setup'"));

            var exExactDup = Assert.Throws<SubcoreException>(() => ScenarioParser.Parse("""{ "seed": "a", "seed": "b" }"""));
            Assert.That(exExactDup!.Message, Does.StartWith("Line 1:").And.Contain("Duplicate key"));
        }
    }
}
