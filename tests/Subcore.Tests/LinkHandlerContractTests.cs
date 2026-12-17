using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Link;
using Subcore.Core.Scenarios;
using Subcore.Link;

namespace Subcore.Tests;

[TestFixture]
public class LinkHandlerContractTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-link-contracts-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    private static JsonElement Serialize(object value) =>
        LinkProtocol.ToJsonElement(value)!.Value;

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Test]
    public void ActionContracts_spawn_parses_validates_and_preserves_wire_format()
    {
        var req = ActionContracts.ParseSpawn(Serialize(new SpawnRequest(
            Def: "Steel",
            Count: 250,
            X: 12,
            Z: 34,
            Stuff: "WoodLog",
            Quality: "Good")));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(req.Def, Is.EqualTo("Steel"));
            Assert.That(req.Count, Is.EqualTo(ActionContracts.MaxSpawnCount));
            Assert.That(req.X, Is.EqualTo(12));
            Assert.That(req.Z, Is.EqualTo(34));
            Assert.That(req.Stuff, Is.EqualTo("WoodLog"));
            Assert.That(req.Quality, Is.EqualTo("Good"));
        }

        var response = ActionContracts.BuildSpawnResult("Steel", 75, [101, 102], 12, 34);
        var wire = Serialize(response);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(wire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(wire.GetProperty("def").GetString(), Is.EqualTo("Steel"));
            Assert.That(wire.GetProperty("count").GetInt32(), Is.EqualTo(75));
            Assert.That(wire.GetProperty("spawned_ids").EnumerateArray().Select(static e => e.GetInt32()), Is.EqualTo([101, 102]));
            Assert.That(wire.GetProperty("position").GetProperty("x").GetInt32(), Is.EqualTo(12));
            Assert.That(wire.GetProperty("position").GetProperty("z").GetInt32(), Is.EqualTo(34));
            Assert.That(wire.GetProperty("summary").GetString(), Is.EqualTo("Spawned 75x Steel at (12, 34)"));
        }

        var missingTarget = Assert.Throws<LinkTransportException>(() => ActionContracts.ParseSpawn(ParseJson("{}")));
        Assert.That(missingTarget!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));

        var partialCoords = Assert.Throws<LinkTransportException>(() => ActionContracts.ParseSpawn(ParseJson("""{"def":"Steel","x":10}""")));
        Assert.That(partialCoords!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
    }

    private sealed record FakeThingDef(string DefName, bool IsRace);

    private sealed record FakePawnKindDef(string DefName, FakeThingDef? Race);

    [Test]
    public void ActionContracts_resolve_spawn_target_handles_races_items_kinds_and_errors()
    {
        var steel = new FakeThingDef("Steel", IsRace: false);
        var muffaloRace = new FakeThingDef("Muffalo", IsRace: true);
        var humanRace = new FakeThingDef("Human", IsRace: true);
        var weirdRace = new FakeThingDef("WeirdAnimal", IsRace: true);
        var orphanRace = new FakeThingDef("OrphanRace", IsRace: true);

        var thingDefs = new Dictionary<string, FakeThingDef>(StringComparer.Ordinal)
        {
            [steel.DefName] = steel,
            [muffaloRace.DefName] = muffaloRace,
            [humanRace.DefName] = humanRace,
            [weirdRace.DefName] = weirdRace,
            [orphanRace.DefName] = orphanRace,
        };

        var muffaloAltKind = new FakePawnKindDef("MuffaloCaravan", muffaloRace);
        var muffaloKind = new FakePawnKindDef("Muffalo", muffaloRace);
        var colonistKind = new FakePawnKindDef("Colonist", humanRace);
        var weirdWrongKind = new FakePawnKindDef("WeirdAnimal", humanRace);
        var weirdActualKind = new FakePawnKindDef("WeirdAnimal_Wild", weirdRace);

        FakePawnKindDef[] allKinds = [muffaloAltKind, muffaloKind, colonistKind, weirdWrongKind, weirdActualKind];
        var kindsByName = allKinds.ToDictionary(static k => k.DefName, StringComparer.Ordinal);

        SpawnTargetResolution<FakeThingDef, FakePawnKindDef> Resolve(SpawnRequest request) =>
            ActionContracts.ResolveSpawnTarget(
                request,
                name => thingDefs.GetValueOrDefault(name),
                static td => td.IsRace,
                name => kindsByName.GetValueOrDefault(name),
                static pk => pk.Race,
                () => allKinds);

        using (Assert.EnterMultipleScope())
        {
            // Animal whose ThingDef and PawnKindDef share a name picks the same-named PawnKindDef (not ThingDef or an earlier kind).
            var muffalo = Resolve(ActionContracts.ParseSpawn(ParseJson("""{"def":"Muffalo","count":3}""")));
            Assert.That(muffalo.ThingDef, Is.Null);
            Assert.That(muffalo.PawnKindDef, Is.EqualTo(muffaloKind));

            // Race ThingDef without a same-named PawnKindDef falls back to the first PawnKindDef with that race.
            var human = Resolve(new SpawnRequest(Def: "Human"));
            Assert.That(human.ThingDef, Is.Null);
            Assert.That(human.PawnKindDef, Is.EqualTo(colonistKind));

            // Same-named PawnKindDef with a different race is skipped in favor of the first PawnKindDef whose race matches.
            var weird = Resolve(new SpawnRequest(Def: "WeirdAnimal"));
            Assert.That(weird.ThingDef, Is.Null);
            Assert.That(weird.PawnKindDef, Is.EqualTo(weirdActualKind));

            // Regular item ThingDef stays a ThingDef.
            var item = Resolve(new SpawnRequest(Def: "Steel", Count: 50));
            Assert.That(item.ThingDef, Is.EqualTo(steel));
            Assert.That(item.PawnKindDef, Is.Null);

            // PawnKindDef without a matching ThingDef name resolves as a pawn.
            var colonist = Resolve(new SpawnRequest(Def: "Colonist"));
            Assert.That(colonist.ThingDef, Is.Null);
            Assert.That(colonist.PawnKindDef, Is.EqualTo(colonistKind));

            // Explicit kind parameter resolves directly to that PawnKindDef.
            var explicitKind = Resolve(new SpawnRequest(Def: "Steel", Kind: "MuffaloCaravan"));
            Assert.That(explicitKind.ThingDef, Is.Null);
            Assert.That(explicitKind.PawnKindDef, Is.EqualTo(muffaloAltKind));
        }

        var orphanErr = Assert.Throws<LinkTransportException>(() => Resolve(new SpawnRequest(Def: "OrphanRace")));
        Assert.That(orphanErr!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
        Assert.That(orphanErr.Message, Does.Contain("OrphanRace"));

        var unknownKindErr = Assert.Throws<LinkTransportException>(() => Resolve(new SpawnRequest(Kind: "NoSuchKind")));
        Assert.That(unknownKindErr!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));

        var unknownDefErr = Assert.Throws<LinkTransportException>(() => Resolve(new SpawnRequest(Def: "NoSuchDef")));
        Assert.That(unknownDefErr!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
    }

    [Test]
    public void ActionContracts_incident_time_pawn_dev_action_and_save_reload_preserve_wire_format_and_reject_invalid()
    {
        var incReq = ActionContracts.ParseIncident(Serialize(new IncidentRequest("RaidEnemy", Forced: false, Points: 450.5, Faction: "hostile")));
        Assert.That(incReq, Is.EqualTo(new IncidentRequest("RaidEnemy", false, 450.5, "hostile")));
        var incDefaultReq = ActionContracts.ParseIncident(ParseJson("""{"def":"RaidEnemy"}"""));
        Assert.That(incDefaultReq.Forced, Is.True);
        var incWire = Serialize(ActionContracts.BuildIncidentResult("RaidEnemy", true, 450f));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(incWire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(incWire.GetProperty("executed").GetBoolean(), Is.True);
            Assert.That(incWire.GetProperty("allowed").GetBoolean(), Is.True);
            Assert.That(incWire.GetProperty("def").GetString(), Is.EqualTo("RaidEnemy"));
            Assert.That(incWire.GetProperty("points").GetSingle(), Is.EqualTo(450f));
            Assert.That(incWire.GetProperty("summary").GetString(), Does.Contain("RaidEnemy"));
        }

        // Unforced incident checks CanFireNow first and reports clearly when disallowed without calling TryExecute.
        var unforcedTryExecuteCalled = false;
        var blocked = ActionContracts.ExecuteIncident(
            new IncidentRequest("RaidEnemy", Forced: false),
            "RaidEnemy",
            450f,
            canFireNow: () => false,
            tryExecute: () =>
            {
                unforcedTryExecuteCalled = true;
                return true;
            });
        var blockedWire = Serialize(blocked);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(unforcedTryExecuteCalled, Is.False);
            Assert.That(blockedWire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(blockedWire.GetProperty("executed").GetBoolean(), Is.False);
            Assert.That(blockedWire.GetProperty("allowed").GetBoolean(), Is.False);
            Assert.That(blockedWire.GetProperty("reason").GetString(), Does.Contain("CanFireNow"));
            Assert.That(blockedWire.GetProperty("summary").GetString(), Does.Contain("not allowed").And.Contain("not executed"));
        }

        // Unforced incident executes when CanFireNow allows it.
        var allowed = ActionContracts.ExecuteIncident(
            new IncidentRequest("RaidEnemy", Forced: false),
            "RaidEnemy",
            450f,
            canFireNow: () => true,
            tryExecute: () => true);
        Assert.That(allowed.Executed, Is.True);
        Assert.That(allowed.Allowed, Is.True);

        // Forced incident skips CanFireNow and calls TryExecute directly.
        var forcedCanFireChecked = false;
        var forced = ActionContracts.ExecuteIncident(
            new IncidentRequest("RaidEnemy", Forced: true),
            "RaidEnemy",
            450f,
            canFireNow: () =>
            {
                forcedCanFireChecked = true;
                return false;
            },
            tryExecute: () => true);
        Assert.That(forcedCanFireChecked, Is.False);
        Assert.That(forced.Executed, Is.True);

        Assert.Throws<LinkTransportException>(() => ActionContracts.ParseIncident(ParseJson("{}")));

        var instantTime = ActionContracts.ParseTime(ParseJson("""{"speed":"Superfast","paused":false}"""));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(instantTime.InstantOnly, Is.True);
            Assert.That(instantTime.SpeedValue, Is.EqualTo(3));
            Assert.That(instantTime.Paused, Is.False);
        }

        var numericSpeed = ActionContracts.ParseTime(ParseJson("""{"speed":2}"""));
        Assert.That(numericSpeed.SpeedValue, Is.EqualTo(2));

        var stringNumericSpeed = ActionContracts.ParseTime(ParseJson("""{"speed":"4"}"""));
        Assert.That(stringNumericSpeed.SpeedValue, Is.EqualTo(4));

        var advanceTime = ActionContracts.ParseTime(Serialize(new ActTimeRequest(Ticks: 600, Days: 0.5)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(advanceTime.InstantOnly, Is.False);
            Assert.That(advanceTime.TargetTicks, Is.EqualTo(30600));
        }

        var instantWire = Serialize(ActionContracts.BuildTimeInstantResult(1200, "Fast", false));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(instantWire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(instantWire.GetProperty("ticks_game").GetInt32(), Is.EqualTo(1200));
            Assert.That(instantWire.GetProperty("time_speed").GetString(), Is.EqualTo("Fast"));
            Assert.That(instantWire.GetProperty("paused").GetBoolean(), Is.False);
        }

        var advanceWire = Serialize(ActionContracts.BuildTimeAdvanceResult(6000, 12000, 42));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(advanceWire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(advanceWire.GetProperty("ticks_advanced").GetInt32(), Is.EqualTo(6000));
            Assert.That(advanceWire.GetProperty("ticks_game").GetInt32(), Is.EqualTo(12000));
            Assert.That(advanceWire.GetProperty("days_passed").GetDouble(), Is.EqualTo(0.1).Within(1e-6));
            Assert.That(advanceWire.GetProperty("elapsed_ms").GetInt64(), Is.EqualTo(42));
        }

        Assert.Throws<LinkTransportException>(() => ActionContracts.ParseTime(ParseJson("""{"ticks":-1}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParseTime(ParseJson("""{"speed":9}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParseTime(ParseJson("""{"speed":"Warp"}""")));

        var pawnReq = ActionContracts.ParsePawn(Serialize(new PawnActionRequest("add_hediff", "Bob", Hediff: "Flu")));
        Assert.That(pawnReq.Action, Is.EqualTo("add_hediff"));
        Assert.That(pawnReq.Hediff, Is.EqualTo("Flu"));
        Assert.That(pawnReq.Severity, Is.Null);
        var pawnWithSeverity = ActionContracts.ParsePawn(ParseJson("""{"action":"add_hediff","target":"Bob","hediff":"Flu","severity":0.4}"""));
        Assert.That(pawnWithSeverity.Severity, Is.EqualTo(0.4).Within(1e-6));
        var pawnDraft = ActionContracts.ParsePawn(ParseJson("""{"action":"draft","target":"Bob"}"""));
        Assert.That(pawnDraft.Action, Is.EqualTo("draft"));
        var pawnUndraft = ActionContracts.ParsePawn(ParseJson("""{"action":"undraft","target":"Bob"}"""));
        Assert.That(pawnUndraft.Action, Is.EqualTo("undraft"));
        var pawnWire = Serialize(ActionContracts.BuildPawnResult("Added hediff Flu to Bob", 42, "Bob", false, false, 0.95f));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(pawnWire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(pawnWire.GetProperty("pawn_id").GetInt32(), Is.EqualTo(42));
            Assert.That(pawnWire.GetProperty("pawn_name").GetString(), Is.EqualTo("Bob"));
            Assert.That(pawnWire.GetProperty("dead").GetBoolean(), Is.False);
            Assert.That(pawnWire.GetProperty("downed").GetBoolean(), Is.False);
            Assert.That(pawnWire.GetProperty("health_pct").GetSingle(), Is.EqualTo(0.95f).Within(1e-4));
        }
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"add_hediff","target":"Bob"}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"fly","target":"Bob"}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"add_hediff","target":"Bob","hediff":"Flu","severity":0}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"add_hediff","target":"Bob","hediff":"Flu","severity":-0.2}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ValidatePawnAction("add_hediff", "Bob", hediff: "Flu", severity: double.NaN));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ValidatePawnAction("add_hediff", "Bob", hediff: "Flu", severity: double.PositiveInfinity));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"heal","target":"Bob","severity":0.4}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"remove_hediff","target":"Bob","hediff":"Flu","severity":0.4}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"draft","target":"Bob","hediff":"Flu"}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"heal","target":"Bob","amount":5}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"heal","target":"Bob","damage_def":"Cut"}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"heal","target":"Bob","job":"Wait"}""")));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParsePawn(ParseJson("""{"action":"heal","target":"Bob","x":10}""")));

        var devList = ActionContracts.ParseDevAction(ParseJson("""{"list":true}"""));
        Assert.That(devList.List, Is.True);
        var devListWire = Serialize(ActionContracts.BuildDevActionListResult(["General/Heal"], "Heal"));
        Assert.That(devListWire.GetProperty("count").GetInt32(), Is.EqualTo(1));
        Assert.That(devListWire.GetProperty("actions")[0].GetString(), Is.EqualTo("General/Heal"));
        var devExecWire = Serialize(ActionContracts.BuildDevActionExecResult("General/Heal", "Heal", "General"));
        Assert.That(devExecWire.GetProperty("action_name").GetString(), Is.EqualTo("Heal"));
        Assert.That(devExecWire.GetProperty("category").GetString(), Is.EqualTo("General"));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParseDevAction(ParseJson("{}")));

        Assert.That(ActionContracts.ParseSaveReload(null).SaveName, Is.EqualTo(ActionContracts.DefaultSaveName));
        Assert.Throws<LinkTransportException>(() => ActionContracts.ParseSaveReload(ParseJson("""{"save_name":"   "}""")));
        var saveWire = Serialize(ActionContracts.BuildSaveReloadResult("slot1", 500, 3));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saveWire.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(saveWire.GetProperty("save_name").GetString(), Is.EqualTo("slot1"));
            Assert.That(saveWire.GetProperty("ticks_game").GetInt32(), Is.EqualTo(500));
            Assert.That(saveWire.GetProperty("colonists").GetInt32(), Is.EqualTo(3));
        }
    }

    [Test]
    public void StateContracts_parse_validate_and_preserve_wire_format()
    {
        var pawnsById = StateContracts.ParsePawns(ParseJson("""{"id":42}"""));
        Assert.That(pawnsById.IdNumber, Is.EqualTo(42));
        var pawnsByStringId = StateContracts.ParsePawns(ParseJson("""{"id":"42"}"""));
        Assert.That(pawnsByStringId.IdNumber, Is.EqualTo(42));
        Assert.That(pawnsByStringId.IdText, Is.EqualTo("42"));
        var pawnsList = StateContracts.ParsePawns(ParseJson("""{"filter":"hostiles","kind":"Mercenary","limit":999}"""));
        Assert.That(pawnsList.Filter, Is.EqualTo("hostiles"));
        Assert.That(pawnsList.Limit, Is.EqualTo(StateContracts.MaxLimit));
        Assert.Throws<LinkTransportException>(() => StateContracts.ParsePawns(ParseJson("""{"filter":"martians"}""")));

        var thingsReq = StateContracts.ParseThings(ParseJson("""{"def":"Steel","x":10,"z":20,"radius":-5,"limit":0}"""));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(thingsReq.Def, Is.EqualTo("Steel"));
            Assert.That(thingsReq.X, Is.EqualTo(10));
            Assert.That(thingsReq.Z, Is.EqualTo(20));
            Assert.That(thingsReq.Radius, Is.EqualTo(0));
            Assert.That(thingsReq.Limit, Is.EqualTo(StateContracts.DefaultLimit));
        }
        Assert.Throws<LinkTransportException>(() => StateContracts.ParseThings(ParseJson("""{"x":10}""")));

        var defReq = StateContracts.ParseDef(Serialize(new StateDefRequest("Steel", "ThingDef", "label")));
        Assert.That(defReq, Is.EqualTo(new StateDefRequest("Steel", "ThingDef", "label")));
        Assert.Throws<LinkTransportException>(() => StateContracts.ParseDef(ParseJson("{}")));

        Assert.That(StateContracts.ParseMessages(null).Limit, Is.EqualTo(StateContracts.DefaultMessagesLimit));
        Assert.That(StateContracts.ParseMessages(ParseJson("""{"limit":500}""")).Limit, Is.EqualTo(StateContracts.MaxLimit));

        var overview = new StateOverviewResult(
            TicksGame: 12000,
            DaysPassed: 2,
            DateString: "2nd of Aprimay, 5500",
            TimeSpeed: "Normal",
            Paused: false,
            MapCount: 1,
            MapSize: new LinkGridPoint(250, 250),
            Biome: "TemperateForest",
            ColonistCount: 3,
            PrisonerCount: 1,
            AnimalCount: 2,
            HostileCount: 0,
            WealthTotal: 15000f,
            WealthItems: 5000f,
            WealthBuildings: 7000f,
            WealthPawns: 3000f,
            Storyteller: new DefLabelSummary("Cassandra", "Cassandra Classic"),
            Difficulty: new DefLabelSummary("Rough", "Strive to Survive"),
            ThreatPoints: 320f);
        var overviewWire = Serialize(overview);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(overviewWire.GetProperty("ticks_game").GetInt32(), Is.EqualTo(12000));
            Assert.That(overviewWire.GetProperty("map_size").GetProperty("x").GetInt32(), Is.EqualTo(250));
            Assert.That(overviewWire.GetProperty("map_size").GetProperty("z").GetInt32(), Is.EqualTo(250));
            Assert.That(overviewWire.GetProperty("storyteller").GetProperty("def_name").GetString(), Is.EqualTo("Cassandra"));
            Assert.That(overviewWire.GetProperty("difficulty").GetProperty("label").GetString(), Is.EqualTo("Strive to Survive"));
            Assert.That(overviewWire.TryGetProperty("program_state", out _), Is.False);
        }

        var storyteller = new StateStorytellerResult(
            StorytellerDef: "Cassandra",
            StorytellerLabel: "Cassandra Classic",
            DifficultyDef: "Rough",
            DifficultyLabel: "Strive to Survive",
            ThreatPoints: 400f,
            TicksGame: 20000,
            DaysPassed: 1,
            QueuedIncidents: new CappedListResult<QueuedIncidentInfo>(1, 0, [new QueuedIncidentInfo("RaidEnemy", 25000, 5000, "Map", 400f)]),
            LastFireTicks: new CappedListResult<LastFireTickInfo>(1, 0, [new LastFireTickInfo("VisitorGroup", 10000, 10000)]),
            RecentIncidents: new CappedListResult<RecentIncidentInfo>(0, 0, []),
            IncidentCounts: new StorytellerIncidentCounts(1, 1, 0, 2, 1));
        var stWire = Serialize(storyteller);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(stWire.GetProperty("storyteller_def").GetString(), Is.EqualTo("Cassandra"));
            Assert.That(stWire.GetProperty("last_fire_ticks").GetProperty("items")[0].GetProperty("def_name").GetString(), Is.EqualTo("VisitorGroup"));
            Assert.That(stWire.GetProperty("incident_counts").GetProperty("num_raids_enemy").GetInt32(), Is.EqualTo(2));
        }
    }

    [Test]
    public void CaptureContracts_parse_validate_compute_paths_and_round_trip_wire_format()
    {
        var screenReq = CaptureContracts.ParseScreen(Serialize(new CaptureScreenRequest("/tmp/a.png", WaitFrames: 99, TimeoutMs: 10)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(screenReq.OutputPath, Is.EqualTo("/tmp/a.png"));
            Assert.That(screenReq.WaitFrames, Is.EqualTo(CaptureContracts.MaxWaitFrames));
            Assert.That(screenReq.TimeoutMs, Is.EqualTo(CaptureContracts.MinTimeoutMs));
        }
        Assert.Throws<LinkTransportException>(() => CaptureContracts.ParseScreen(ParseJson("{}")));

        var defReq = CaptureContracts.ParseDef(Serialize(new CaptureDefRequest("Table2x2c", "/tmp/table.png", Rotation: "North", AllRotations: false, Size: 9999)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(defReq.Def, Is.EqualTo("Table2x2c"));
            Assert.That(defReq.RotationNames, Is.EqualTo(["north"]));
            Assert.That(defReq.Size, Is.EqualTo(CaptureContracts.MaxDefSize));
        }

        var folder = Path.GetFullPath("/tmp");
        Assert.That(
            CaptureContracts.GetRotationOutputPath(Path.Combine(folder, "table.png"), "north", allRotations: true),
            Is.EqualTo(Path.Combine(folder, "table_north.png")));
        Assert.That(
            CaptureContracts.GetRotationOutputPath("/tmp/table.png", "south", allRotations: false),
            Is.EqualTo("/tmp/table.png"));

        var pixelRect = CaptureContracts.ComputePixelRect(new CaptureRectDto(10.4f, 20.6f, 100f, 50f), 1.5f);
        Assert.That(pixelRect, Is.EqualTo(new CapturePixelRectDto(16, 31, 150, 75)));

        Assert.Throws<LinkTransportException>(() => CaptureContracts.ParseDef(ParseJson("""{"output_path":"/tmp/x.png"}""")));
        Assert.Throws<LinkTransportException>(() => CaptureContracts.ParseDef(ParseJson("""{"def":"Steel","output_path":"/tmp/x.png","rotation":"diagonal"}""")));

        var mapReq = CaptureContracts.ParseMap(Serialize(new CaptureMapRequest("/tmp/m.png", X: 50, Z: 60, Zoom: 18.5f)));
        Assert.That(mapReq.X, Is.EqualTo(50));
        Assert.That(mapReq.Z, Is.EqualTo(60));
        Assert.That(mapReq.Zoom, Is.EqualTo(18.5f));
    }

    [TestCase(new[] { 7, 7, 7 }, true)]
    [TestCase(new[] { 7, 7, 8 }, false)]
    [TestCase(new int[0], true)]
    public void IsSingleColor_spots_blank_pictures(int[] colors, bool expected) =>
        Assert.That(CaptureContracts.IsSingleColor(colors), Is.EqualTo(expected));

    [Test]
    public void XmlAndCSharpHotReloadContracts_parse_validate_and_round_trip_wire_format()
    {
        var xmlReq = XmlHotReloadContracts.ParseRequest(Serialize(new XmlHotReloadRequest(
            ModPackageId: "author.testmod",
            ChangedXmlFiles: ["Defs/ThingDefs.xml"],
            ChangedTextures: [new XmlTextureReplacement(@"\Items\Sword", "/tmp/Sword.png")],
            AllowNewDefs: false)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(xmlReq.ModPackageId, Is.EqualTo("author.testmod"));
            Assert.That(xmlReq.ChangedXmlFiles, Is.EqualTo(["Defs/ThingDefs.xml"]));
            Assert.That(xmlReq.ChangedTextures, Has.Count.EqualTo(1));
            Assert.That(xmlReq.ChangedTextures[0].TexPath, Is.EqualTo("Items/Sword"));
            Assert.That(xmlReq.AllowNewDefs, Is.False);
        }

        // Legacy parameter aliases must remain accepted for older Core clients.
        var legacyXmlReq = XmlHotReloadContracts.ParseRequest(ParseJson("""{"mod_id":"legacy.mod","changed_files":["Defs/A.xml"]}"""));
        Assert.That(legacyXmlReq.ModPackageId, Is.EqualTo("legacy.mod"));
        Assert.That(legacyXmlReq.ChangedXmlFiles, Is.EqualTo(["Defs/A.xml"]));
        Assert.That(legacyXmlReq.AllowNewDefs, Is.True);

        var xmlSuccess = XmlHotReloadContracts.BuildSuccessResponse(0.42, 2, 1);
        var xmlWire = Serialize(xmlSuccess);
        var xmlRoundTrip = xmlWire.Deserialize<XmlHotReloadResult>(LinkProtocol.JsonOptions);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(xmlRoundTrip, Is.Not.Null);
            Assert.That(xmlRoundTrip!.Ok, Is.True);
            Assert.That(xmlRoundTrip.Reloaded, Is.True);
            Assert.That(xmlRoundTrip.RestartRequired, Is.False);
            Assert.That(xmlRoundTrip.ElapsedSeconds, Is.EqualTo(0.42).Within(1e-6));
            Assert.That(xmlRoundTrip.TexturesReplaced, Is.EqualTo(2));
            Assert.That(xmlRoundTrip.NewDefsRegistered, Is.EqualTo(1));
            Assert.That(xmlRoundTrip.RestartReasons, Is.Empty);
            Assert.That(xmlRoundTrip.Errors, Is.Empty);
            Assert.That(xmlRoundTrip.Summary, Is.EqualTo(xmlSuccess.Summary));
        }

        var xmlRemoved = XmlHotReloadContracts.BuildRemovedDefsRestartResponse(["DefA", "DefB"], 0.1);
        Assert.That(xmlRemoved.RestartRequired, Is.True);
        Assert.That(xmlRemoved.RestartReasons, Is.EqualTo(["Removed def(s): DefA, DefB"]));

        var xmlNewDisallowed = XmlHotReloadContracts.BuildNewDefsRestartResponse(["DefC"], allowNewDefs: false, 0.1);
        Assert.That(xmlNewDisallowed.RestartReasons[0], Does.Contain("allow_new_defs=false"));

        var mvid = Guid.NewGuid();
        var csReq = new CSharpReloadRequest(
            AssemblyName: "HotMod",
            ExpectedMvid: mvid.ToString("D"),
            MetadataDeltaBase64: Convert.ToBase64String([1, 2, 3]),
            IlDeltaBase64: Convert.ToBase64String([4, 5]),
            PdbDeltaBase64: Convert.ToBase64String([6]),
            UpdatedMethodTokens: [0x06000001, 0x06000002]);
        var parsedCs = CSharpHotReloadContracts.ParseReloadRequest(Serialize(csReq));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(parsedCs.AssemblyName, Is.EqualTo("HotMod"));
            Assert.That(parsedCs.ExpectedMvid, Is.EqualTo(mvid));
            Assert.That(parsedCs.MetadataDelta, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(parsedCs.IlDelta, Is.EqualTo(new byte[] { 4, 5 }));
            Assert.That(parsedCs.PdbDelta, Is.EqualTo(new byte[] { 6 }));
            Assert.That(parsedCs.UpdatedMethodTokens, Is.EqualTo([0x06000001, 0x06000002]));
        }

        var csApplied = CSharpHotReloadContracts.BuildAppliedResponse("HotMod", 2, false, null, 3.5);
        var csWire = Serialize(csApplied);
        Assert.That(csWire.TryGetProperty("restart_reason", out _), Is.False);
        var csRoundTrip = csWire.Deserialize<CSharpReloadRpcResponse>(LinkProtocol.JsonOptions);
        Assert.That(csRoundTrip, Is.EqualTo(csApplied));

        Assert.Throws<LinkTransportException>(() => CSharpHotReloadContracts.ParseReloadRequest(ParseJson("{}")));
        Assert.Throws<LinkTransportException>(() => CSharpHotReloadContracts.ParseReloadRequest(
            ParseJson("""{"assembly_name":"HotMod","expected_mvid":"not-a-guid","metadata_delta_base64":"","il_delta_base64":"","pdb_delta_base64":""}""")));
        Assert.Throws<LinkTransportException>(() => CSharpHotReloadContracts.ParseReloadRequest(
            ParseJson($$"""{"assembly_name":"HotMod","expected_mvid":"{{mvid:D}}","metadata_delta_base64":"!!!","il_delta_base64":"","pdb_delta_base64":""}""")));
    }

    [Test]
    public void HarmonyFastSimPerfInspectAndUiTreeContracts_preserve_wire_format_and_validation()
    {
        var harmonyReq = HarmonyRuntimeContracts.ParseRequest(ParseJson("""{"mod":" author.mod ","target":" Pawn.Tick ","limit":9999}"""));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(harmonyReq.Mod, Is.EqualTo("author.mod"));
            Assert.That(harmonyReq.Target, Is.EqualTo("Pawn.Tick"));
            Assert.That(harmonyReq.Limit, Is.EqualTo(HarmonyRuntimeContracts.MaxLimit));
            Assert.That(HarmonyRuntimeContracts.MatchesModFilter("author.mod", "author.mod", "owner", "Asm"), Is.True);
            Assert.That(HarmonyRuntimeContracts.MatchesModFilter("Asm", "other", "owner", "Asm"), Is.True);
            Assert.That(HarmonyRuntimeContracts.MatchesModFilter("nope", "other", "owner", "Asm"), Is.False);
        }

        var unavailWire = Serialize(HarmonyRuntimeContracts.BuildUnavailableResponse("Harmony is not loaded."));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(unavailWire.GetProperty("harmony_loaded").GetBoolean(), Is.False);
            Assert.That(unavailWire.GetProperty("note").GetString(), Is.EqualTo("Harmony is not loaded."));
            Assert.That(unavailWire.TryGetProperty("total_patches", out _), Is.False);
            Assert.That(unavailWire.TryGetProperty("left_out", out _), Is.False);
        }

        var loadedWire = Serialize(HarmonyRuntimeContracts.BuildLoadedResponse(
            "3.0.0",
            [
                new HarmonyRuntimeMethodEntry("Verse.Pawn.Tick()", "Assembly-CSharp", [
                    new HarmonyRuntimePatchEntry("Postfix", "owner.mod", "author.mod", "ModAsm", "Mod.Patch", "Postfix", 400, 0, [], [], false, null),
                ]),
            ],
            limit: 10));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(loadedWire.GetProperty("harmony_loaded").GetBoolean(), Is.True);
            Assert.That(loadedWire.GetProperty("harmony_version").GetString(), Is.EqualTo("3.0.0"));
            Assert.That(loadedWire.GetProperty("total_methods").GetInt32(), Is.EqualTo(1));
            Assert.That(loadedWire.GetProperty("total_patches").GetInt32(), Is.EqualTo(1));
            Assert.That(loadedWire.GetProperty("left_out").GetInt32(), Is.EqualTo(0));
            Assert.That(loadedWire.TryGetProperty("note", out _), Is.False);
        }

        var simAdvReq = FastSimContracts.ParseAdvance(Serialize(new SimAdvanceRequest(Days: 0.5, Seed: "s1", StorytellerOnly: true, SliceMs: 200, MaxWallSeconds: 0)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(simAdvReq.TicksRequested, Is.EqualTo(30000));
            Assert.That(simAdvReq.StorytellerOnly, Is.True);
            Assert.That(simAdvReq.SliceMs, Is.EqualTo(FastSimContracts.MaxSliceMs));
            Assert.That(simAdvReq.MaxWallSeconds, Is.EqualTo(1));
        }
        Assert.Throws<LinkTransportException>(() => FastSimContracts.ParseAdvance(ParseJson("{}")));
        Assert.Throws<LinkTransportException>(() => FastSimContracts.ParseAdvance(ParseJson("""{"days":1000000}""")));

        var simAdvResp = FastSimContracts.BuildAdvanceResponse(
            storytellerOnly: false,
            seed: "s1",
            ticksRequested: 6000,
            ticksAdvanced: 6000,
            ticksGame: 12000,
            rawWallSeconds: 1.0,
            observedMinTps: 4500.0,
            timedOut: false,
            incidentCounts: new Dictionary<string, int> { ["RaidEnemy"] = 2 });
        var simAdvRoundTrip = Serialize(simAdvResp).Deserialize<SimAdvanceResponse>(LinkProtocol.JsonOptions);
        Assert.That(simAdvRoundTrip, Is.Not.Null);
        Assert.That(simAdvRoundTrip!.TotalIncidents, Is.EqualTo(2));
        Assert.That(simAdvRoundTrip.IncidentCounts["RaidEnemy"], Is.EqualTo(2));

        var perfReq = PerfContracts.ParseRequest(ParseJson("""{"sample_ms":99999,"sample_ticks":9999,"profile_methods":true,"top":99}"""));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(perfReq.SampleMs, Is.EqualTo(PerfContracts.MaxSampleMs));
            Assert.That(perfReq.SampleTicks, Is.EqualTo(PerfContracts.MaxSampleTicks));
            Assert.That(perfReq.ProfileMethods, Is.True);
            Assert.That(perfReq.Top, Is.EqualTo(MethodProfileAggregator.MaxTopN));
        }

        var methodProfile = new MethodProfileResult(
            Enabled: true,
            Mode: "harmony_and_components",
            InstrumentedCount: 4,
            TotalTrackedMethods: 1,
            TicksSampled: 60,
            SampledElapsedMs: 1000.0,
            AttributedTotalMs: 12.0,
            UnattributedMs: 988.0,
            UnattributedPct: 98.8,
            UnattributedBytesPerTick: 128.0,
            UnattributedSummary: "Unattributed/vanilla: 988.00 ms (98.8% of 1000.00 ms), 128 B/tick",
            TopMethods: [new MethodProfileEntry("Mod.Comp.CompTick", "author.mod", 60, 0.2, 0.4, 12.0, 64.0)]);
        var perfResp = PerfContracts.BuildResponse(
            ticksSampled: 60,
            elapsedMs: 1000.0,
            ticksGame: 5000,
            paused: false,
            timeSpeed: "Normal",
            tickRateMultiplier: 1.0f,
            hasTpsSample: true,
            lastInstantTps: 60.0,
            minObservedTps: 58.5,
            tickLists: new PerfTickListsInfo(10, 5, 2, 100, 4),
            components: new PerfComponentsInfo(0.5, new CappedListResult<PerfComponentEntry>(0, 0, []), new CappedListResult<PerfComponentEntry>(0, 0, [])),
            memory: new PerfMemoryInfo(128.5, 512.0, 10, 2, 1),
            methodProfile: methodProfile);
        var perfWire = Serialize(perfResp);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(perfWire.GetProperty("memory").GetProperty("gc_gen0").GetInt32(), Is.EqualTo(10));
            Assert.That(perfWire.GetProperty("memory").GetProperty("gc_gen1").GetInt32(), Is.EqualTo(2));
            Assert.That(perfWire.GetProperty("memory").GetProperty("gc_gen2").GetInt32(), Is.EqualTo(1));
            var parsedMethodProfile = MethodProfileFormatter.TryParseFromPerfJson(perfWire);
            Assert.That(parsedMethodProfile, Is.Not.Null);
            Assert.That(parsedMethodProfile!.TopMethods[0].Symbol, Is.EqualTo("Mod.Comp.CompTick"));
        }

        Assert.Throws<LinkTransportException>(() => InspectContracts.ParseInspect(ParseJson("{}")));
        Assert.Throws<LinkTransportException>(() => InspectContracts.ParseEval(ParseJson("{}")));
        Assert.Throws<LinkTransportException>(() => InspectContracts.ParseTrace(ParseJson("{}")));

        var uiOptsLimit = UiTreeContracts.ParseRequest(ParseJson("""{"window":"Settings","limit":5,"max_windows":15,"max_widgets":999}"""));
        Assert.That(uiOptsLimit.WindowFilter, Is.EqualTo("Settings"));
        Assert.That(uiOptsLimit.MaxWindows, Is.EqualTo(5));
        Assert.That(uiOptsLimit.MaxWidgets, Is.EqualTo(UiTreeContracts.MaxWidgetsCap));

        var uiOptsLegacy = UiTreeContracts.ParseRequest(ParseJson("""{"max_windows":12}"""));
        Assert.That(uiOptsLegacy.MaxWindows, Is.EqualTo(12));
    }

    [Test]
    public async Task Core_clients_round_trip_through_shared_protocol_parsers_and_shapers_over_socket()
    {
        var socketPath = Path.Combine(_temp, "contracts.sock");
        var host = new HostEnvironment(_temp, name => name is "XDG_CACHE_HOME" or "XDG_RUNTIME_DIR" ? _temp : null);

        using var transport = new LinkSocketTransport(socketPath, (req, _) =>
        {
            object? result = req.Method switch
            {
                LinkMethods.Handshake => new LinkHandshakeResult(
                    LinkMarkers.ProtocolVersion,
                    LinkMarkers.LinkVersion,
                    "1.7.5028",
                    Environment.ProcessId,
                    "Playing",
                    true,
                    ["ludeon.rimworld", LinkMarkers.PackageId],
                    [
                        LinkMethods.Handshake,
                        LinkMethods.Status,
                        LinkMethods.SimSetup,
                        LinkMethods.SimAdvance,
                        LinkMethods.ActSpawn,
                        LinkMethods.StateOverview,
                        LinkMethods.StateStoryteller,
                        LinkMethods.StatePawns,
                        LinkMethods.StateThings,
                        LinkMethods.StateDef,
                        LinkMethods.StatePerf,
                        LinkMethods.CaptureScreen,
                        LinkMethods.CaptureWindowsList,
                    ]),
                LinkMethods.Status => new LinkStatusResult("Playing", 12000, true, 2, 500, 12, 4.5),
                LinkMethods.SimSetup => HandleSimSetup(req.Params),
                LinkMethods.SimAdvance => HandleSimAdvance(req.Params),
                LinkMethods.ActSpawn => HandleSpawn(req.Params),
                LinkMethods.StateOverview => new StateOverviewResult(
                    TicksGame: 12000,
                    DaysPassed: 1,
                    DateString: "1st of Aprimay, 5500",
                    TimeSpeed: "Normal",
                    Paused: false,
                    MapCount: 1,
                    MapSize: new LinkGridPoint(250, 250),
                    Biome: "TemperateForest",
                    ColonistCount: 3,
                    PrisonerCount: 0,
                    AnimalCount: 1,
                    HostileCount: 0,
                    WealthTotal: 8000f,
                    WealthItems: 3000f,
                    WealthBuildings: 3000f,
                    WealthPawns: 2000f,
                    Storyteller: new DefLabelSummary("Cassandra", "Cassandra Classic"),
                    Difficulty: new DefLabelSummary("Rough", "Strive to Survive"),
                    ThreatPoints: 250f),
                LinkMethods.StateStoryteller => new StateStorytellerResult(
                    "Cassandra",
                    "Cassandra Classic",
                    "Rough",
                    "Strive to Survive",
                    250f,
                    12000,
                    1,
                    new CappedListResult<QueuedIncidentInfo>(0, 0, []),
                    new CappedListResult<LastFireTickInfo>(1, 0, [new LastFireTickInfo("TraderCaravanArrival", 6000, 6000)]),
                    new CappedListResult<RecentIncidentInfo>(0, 0, []),
                    new StorytellerIncidentCounts(0, 1, 0, 0, 0)),
                LinkMethods.StatePawns => HandleStatePawns(req.Params),
                LinkMethods.StateThings => HandleStateThings(req.Params),
                LinkMethods.StateDef => HandleStateDef(req.Params),
                LinkMethods.StatePerf => HandleStatePerf(req.Params),
                LinkMethods.CaptureWindowsList => new CaptureWindowsListResponse(
                    Ok: true,
                    Windows:
                    [
                        new CaptureWindowEntryDto(
                            0,
                            "RimWorld.Dialog_ModSettings",
                            "Dialog_ModSettings",
                            new CaptureRectDto(10, 20, 400, 300),
                            1.0f,
                            CaptureContracts.ComputePixelRect(new CaptureRectDto(10, 20, 400, 300), 1.0f)),
                    ],
                    UiScale: 1.0f,
                    ScreenWidth: 1280,
                    ScreenHeight: 720),
                LinkMethods.CaptureScreen => HandleCaptureScreen(req.Params),
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
            };

            return Task.FromResult<object?>(result);
        });
        transport.HasCompletedStartup = true;
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);

        var status = await client.CallAsync<LinkStatusResult>(LinkMethods.Status);
        Assert.That(status.HasMap, Is.True);
        Assert.That(status.TicksGame, Is.EqualTo(12000));

        var captureService = new VisualCaptureService(host);
        var windows = await captureService.ListWindowsAsync(client);
        Assert.That(windows, Has.Count.EqualTo(1));
        Assert.That(windows[0].PixelWidth, Is.EqualTo(400));

        var screen = await captureService.CaptureScreenAsync(client, maxWidth: 640);
        Assert.That(screen.Ok, Is.True);
        Assert.That(screen.Images[0].Width, Is.EqualTo(640));

        var runner = new ScenarioRunner(async (_, _, _, ct) =>
        {
            var c = await LinkClient.ConnectAsync(socketPath, ct: ct).ConfigureAwait(false);
            return new TestScenarioSession(c);
        });

        var scenario = ScenarioParser.Parse("""
            name: contract-roundtrip
            seed: alpha-7
            storyteller: Cassandra
            difficulty: Rough
            run_ticks: 6000
            setup:
              - type: spawn
                def: Steel
                count: 50
            assertions:
              - metric: colonists
                equals: 3
              - metric: pawns
                target: colonists
                equals: 3
              - metric: things
                target: Steel
                equals: 50
              - metric: def_field
                target: ThingDef.Steel.label
                string_equals: steel
              - metric: incident_count
                target: TraderCaravanArrival
                equals: 1
              - metric: max_method_ms
                target: Mod.HotComp.CompTick
                max: 5.0
            """);

        var report = await runner.RunAsync(scenario, mod: null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, report.Error);
            Assert.That(report.SeedsPassed, Is.EqualTo(1));
            Assert.That(report.Runs[0].Assertions.All(static a => a.Passed), Is.True);
        }
    }

    private static SimSetupResponse HandleSimSetup(JsonElement? parameters)
    {
        var parsed = FastSimContracts.ParseSetup(parameters);
        return FastSimContracts.BuildSetupResponse(
            parsed.Seed ?? "subcore",
            12345,
            parsed.Storyteller ?? "Cassandra",
            parsed.Difficulty ?? "Rough",
            0,
            new LinkGridPoint(250, 250),
            parsed.ClearWeather,
            parsed.MuteAudio);
    }

    private static SimAdvanceResponse HandleSimAdvance(JsonElement? parameters)
    {
        var parsed = FastSimContracts.ParseAdvance(parameters);
        return FastSimContracts.BuildAdvanceResponse(
            parsed.StorytellerOnly,
            parsed.Seed,
            parsed.TicksRequested,
            parsed.TicksRequested,
            parsed.TicksRequested,
            rawWallSeconds: 0.5,
            observedMinTps: 10000.0,
            timedOut: false,
            incidentCounts: new Dictionary<string, int>());
    }

    private static SpawnResult HandleSpawn(JsonElement? parameters)
    {
        var parsed = ActionContracts.ParseSpawn(parameters);
        return ActionContracts.BuildSpawnResult(parsed.Def ?? parsed.Kind!, parsed.Count, [1001], parsed.X ?? 50, parsed.Z ?? 50);
    }

    private static CappedListResult<PawnSummaryResult> HandleStatePawns(JsonElement? parameters)
    {
        _ = StateContracts.ParsePawns(parameters);
        return new CappedListResult<PawnSummaryResult>(3, 0, []);
    }

    private static StateThingsListResult HandleStateThings(JsonElement? parameters)
    {
        var parsed = StateContracts.ParseThings(parameters);
        return new StateThingsListResult(50, 50, 0, [
            new ThingSummaryResult(1001, parsed.Def ?? "Steel", "steel", 50, null, null, 100, 100, new LinkGridPoint(50, 50), null),
        ]);
    }

    private static StateDefFieldResult HandleStateDef(JsonElement? parameters)
    {
        var parsed = StateContracts.ParseDef(parameters);
        return new StateDefFieldResult(parsed.DefType ?? "ThingDef", parsed.DefName, parsed.Field ?? "label", "steel", "String");
    }

    private static StatePerfResponse HandleStatePerf(JsonElement? parameters)
    {
        var parsed = PerfContracts.ParseRequest(parameters);
        var profile = parsed.ProfileMethods
            ? new MethodProfileResult(
                Enabled: true,
                Mode: "harmony_and_components",
                InstrumentedCount: 1,
                TotalTrackedMethods: 1,
                TicksSampled: parsed.SampleTicks,
                SampledElapsedMs: 1000.0,
                AttributedTotalMs: 12.0,
                UnattributedMs: 988.0,
                UnattributedPct: 98.8,
                UnattributedBytesPerTick: 0.0,
                UnattributedSummary: "Unattributed/vanilla: 988.00 ms (98.8% of 1000.00 ms), 0 B/tick",
                TopMethods: [new MethodProfileEntry("Mod.HotComp.CompTick", "author.mod", 60, 0.2, 0.3, 12.0, 16.0)])
            : null;
        return PerfContracts.BuildResponse(
            ticksSampled: parsed.SampleTicks,
            elapsedMs: 1000.0,
            ticksGame: 12000,
            paused: false,
            timeSpeed: "Normal",
            tickRateMultiplier: 1.0f,
            hasTpsSample: true,
            lastInstantTps: 60.0,
            minObservedTps: 60.0,
            tickLists: new PerfTickListsInfo(10, 2, 1, 50, 3),
            components: new PerfComponentsInfo(0.1, new CappedListResult<PerfComponentEntry>(0, 0, []), new CappedListResult<PerfComponentEntry>(0, 0, [])),
            memory: new PerfMemoryInfo(100.0, 200.0, 1, 0, 0),
            methodProfile: profile);
    }

    private static CaptureScreenResponse HandleCaptureScreen(JsonElement? parameters)
    {
        var parsed = CaptureContracts.ParseScreen(parameters);
        var pixels = new byte[1280 * 720 * 4];
        PngHelper.EncodeFile(new PngImage(1280, 720, pixels), parsed.OutputPath);
        return new CaptureScreenResponse(
            Ok: true,
            Path: parsed.OutputPath,
            ScreenWidth: 1280,
            ScreenHeight: 720,
            UiScale: 1.0f,
            Bytes: new FileInfo(parsed.OutputPath).Length,
            CaptureMode: "swapchain");
    }

    private sealed class TestScenarioSession(LinkClient client) : IScenarioSession
    {
        public LinkClient Client { get; } = client;
        public (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts() => (0, 0, []);
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }
}
