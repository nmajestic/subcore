using System.Collections;
using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Link;
using TraceOptions = Subcore.Link.TraceOptions;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[NonParallelizable]
public class LinkInspectTraceTests
{
    private sealed class CycleNode
    {
        public string Name { get; set; } = string.Empty;
        public CycleNode? Next { get; set; }
    }

    private sealed class DeepNode(string label, DeepNode? child = null)
    {
        public string Label { get; } = label;
        public DeepNode? Child { get; } = child;
    }

    private sealed class WideObject
    {
        public int F01 => 1;
        public int F02 => 2;
        public int F03 => 3;
        public int F04 => 4;
        public int F05 => 5;
        public int F06 => 6;
        public int F07 => 7;
        public int F08 => 8;
        public int F09 => 9;
        public int F10 => 10;
        public int F11 => 11;
        public int F12 => 12;
        public int F13 => 13;
        public int F14 => 14;
        public int F15 => 15;
        public int F16 => 16;
        public int F17 => 17;
        public int F18 => 18;
        public int F19 => 19;
        public int F20 => 20;
        public int F21 => 21;
        public int F22 => 22;
        public int F23 => 23;
        public int F24 => 24;
        public int F25 => 25;
    }

    private sealed class SampleGameComp
    {
        public string Tag { get; } = "game-comp-ok";
        public int Score { get; set; } = 77;
        public int GetScore() => Score;
    }

    private sealed class SampleMapComp
    {
        public int AlertLevel { get; } = 3;
    }

    private sealed class SamplePowerComp
    {
        public float PowerOutput { get; } = 1250f;
        private readonly string _secretMode = "overdrive";
        public string GetSecretMode() => _secretMode;
    }

    private sealed class SampleStatDef(string defName)
    {
        public string defName { get; } = defName;
    }

    private sealed class SampleStatModifier(string statName, float value)
    {
        public SampleStatDef stat { get; } = new(statName);
        public float value { get; } = value;
    }

    private sealed class SampleDef(string defName)
    {
        public string defName { get; } = defName;
        public List<SampleStatModifier> statBases { get; } =
        [
            new("MaxHitPoints", 100f),
            new("MarketValue", 1.9f),
        ];
    }

    private sealed class SamplePawn
    {
        public int thingIDNumber { get; init; }
        public string LabelShort { get; init; } = string.Empty;
        public bool Dead { get; set; }
        public int HitPoints { get; set; } = 100;
        public List<object> AllComps { get; } = [new SamplePowerComp()];

        public bool IsHealthy() => !Dead && HitPoints > 50;
        public void Kill() => Dead = true;
        public int MutateState() => ++HitPoints;
        public int GetOrAddTag() => ++HitPoints;
        public int GetOrGenerateId() => ++HitPoints;
        public int FindOrCreateSlot() => ++HitPoints;
        public string GetUniqueLoadID() => $"Pawn_{thingIDNumber}";
        [SuppressMessage("CodeQuality", "IDE0051", Justification = "Invoked via reflection by eval test")]
        private int GetPrivateSecret() => 999;
        public int SetHealth(int value)
        {
            HitPoints = value;
            return HitPoints;
        }
    }

    private sealed class ThrowingEnumerable : IEnumerable
    {
        public IEnumerator GetEnumerator() => throw new ObjectDisposedException("DestroyedThing");
    }

    private sealed class ThrowingMidEnumerable : IEnumerable
    {
        public IEnumerator GetEnumerator()
        {
            yield return "first";
            throw new InvalidOperationException("collection mutated");
        }
    }

    private class BaseShadowed
    {
        public string Value => "base";
    }

    private sealed class DerivedShadowed : BaseShadowed
    {
        public new string Value => "derived";
        public string this[int index] => $"idx-{index}";
    }

    public class BaseStaticHolder
    {
        public static string ShadowedProp => "base-static";
    }

    public sealed class DerivedStaticHolder : BaseStaticHolder
    {
        public new static string ShadowedProp => "derived-static";
    }

    private sealed class SampleThing
    {
        public int thingIDNumber { get; init; }
        public SampleDef def { get; init; } = new("Steel");
        public int stackCount { get; init; } = 1;
        public List<object> AllComps { get; } = [new SamplePowerComp()];
    }

    private sealed class SampleMap
    {
        public List<object> components { get; } = [new SampleMapComp()];
        public List<SamplePawn> Pawns { get; } =
        [
            new() { thingIDNumber = 101, LabelShort = "Bob", Dead = false, HitPoints = 100 },
            new() { thingIDNumber = 102, LabelShort = "Alice", Dead = true, HitPoints = 0 },
            new() { thingIDNumber = 103, LabelShort = "Eve", Dead = false, HitPoints = 85 },
        ];
        public List<SampleThing> Things { get; } =
        [
            new() { thingIDNumber = 42, def = new SampleDef("Steel"), stackCount = 75 },
            new() { thingIDNumber = 43, def = new SampleDef("Steel"), stackCount = 25 },
            new() { thingIDNumber = 44, def = new SampleDef("WoodLog"), stackCount = 50 },
        ];
        public List<string> HugeList { get; } = Enumerable.Range(0, 200)
            .Select(i => $"entry-{i:D3}-" + new string('x', 80))
            .ToList();
        public Dictionary<string, int> LargeDict { get; } = Enumerable.Range(0, 40)
            .ToDictionary(i => $"k{i:D2}", i => i);
        public Dictionary<object, string> MixedKeyDict { get; } = new()
        {
            [0] = "int-zero",
            ["0"] = "str-zero",
        };
        public ThrowingEnumerable BrokenList { get; } = new();
        public ThrowingMidEnumerable BrokenMidList { get; } = new();
        public DerivedShadowed Shadowed { get; } = new();
        public List<object> MixedObjects { get; } = [typeof(int), (Action)(() => { })];
        public Process[] EmptyProcesses { get; } = [];
        public List<Process> ProcessList { get; } = [];
        public WideObject Wide { get; } = new();
        public CycleNode CyclicRoot { get; }
        public DeepNode DeepRoot { get; }

        public SampleMap()
        {
            var a = new CycleNode { Name = "A" };
            var b = new CycleNode { Name = "B", Next = a };
            a.Next = b;
            CyclicRoot = a;

            DeepRoot = new DeepNode("L0",
                new DeepNode("L1",
                    new DeepNode("L2",
                        new DeepNode("L3",
                            new DeepNode("L4")))));
        }
    }

    private sealed class SampleGame
    {
        public List<object> components { get; } = [new SampleGameComp()];
        public int Ticks { get; } = 12345;
    }

    public static class SampleStaticHolder
    {
        public static string StaticTag { get; } = "subcore-static-ok";
        public static int StaticCount = 99;
        public static SampleStaticChild Child { get; } = new("nested-static-value");
        public static string? NullMember => null;
    }

    public sealed class SampleStaticChild(string label)
    {
        public string Label { get; } = label;
    }

    public static class TraceTargetFixture
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Compute(int x, string label)
        {
            if (x < 0)
                throw new InvalidOperationException("negative x");
            return (x * 10) + label.Length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void NotifyVoid(string msg)
        {
            _ = msg.Length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Overloaded(int a) => a + 1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Overloaded(string s) => s + "!";

        private static int _refSlot = 7;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static ref int GetRefSlot(int add)
        {
            _refSlot += add;
            return ref _refSlot;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int RecursiveBranch(int depth, int branch)
        {
            if (depth <= 0)
                return branch;

            return RecursiveBranch(depth - 1, (branch * 10) + 1)
                 + RecursiveBranch(depth - 1, (branch * 10) + 2);
        }
    }

    private string _temp = null!;
    private SampleGame _game = null!;
    private SampleMap _map = null!;
    private LiveInspectRootResolver _roots = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-inspect-trace-").FullName;
        _game = new SampleGame();
        _map = new SampleMap();
        _roots = new LiveInspectRootResolver
        {
            ResolveGame = () => _game,
            ResolveMap = () => _map,
            ResolvePawn = idOrName => _map.Pawns.FirstOrDefault(p =>
                string.Equals(p.LabelShort, idOrName, StringComparison.OrdinalIgnoreCase)
                || (int.TryParse(idOrName, out var num) && p.thingIDNumber == num)),
            ResolveThing = id => _map.Things.FirstOrDefault(t => t.thingIDNumber == id),
            ResolveDef = (defName, _) => string.Equals(defName, "Steel", StringComparison.OrdinalIgnoreCase)
                ? new SampleDef("Steel")
                : null,
        };
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [Test]
    public void Inspect_detects_cycles_without_infinite_recursion()
    {
        var result = LiveObjectInspector.Inspect("map.CyclicRoot", _roots, new InspectOptions(MaxDepth: 5, MaxItems: 20, MaxBytes: 4096));
        var raw = result.GetRawText();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("cycles_detected").GetInt32(), Is.GreaterThanOrEqualTo(1));
            Assert.That(raw, Does.Contain("$cycle"));
            Assert.That(Encoding.UTF8.GetByteCount(raw), Is.LessThanOrEqualTo(4096));
        }
    }

    [Test]
    public void Inspect_enforces_max_depth_and_clamps_hard_cap()
    {
        var depth2 = LiveObjectInspector.Inspect("map.DeepRoot", _roots, new InspectOptions(MaxDepth: 2));
        var depth99 = LiveObjectInspector.Inspect("map.DeepRoot", _roots, new InspectOptions(MaxDepth: 99));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(depth2.GetProperty("max_depth").GetInt32(), Is.EqualTo(2));
            Assert.That(depth2.GetProperty("truncated").GetBoolean(), Is.True);
            var l1 = depth2.GetProperty("value").GetProperty("Child");
            Assert.That(l1.GetProperty("Label").GetString(), Is.EqualTo("L1"));
            Assert.That(l1.GetProperty("Child").ValueKind, Is.EqualTo(JsonValueKind.String));

            Assert.That(depth99.GetProperty("max_depth").GetInt32(), Is.EqualTo(LiveObjectInspector.HardMaxDepth));
        }
    }

    [Test]
    public void Inspect_enforces_max_items_on_lists_dicts_and_wide_objects_with_left_out()
    {
        var listResult = LiveObjectInspector.Inspect("map.HugeList", _roots, new InspectOptions(MaxDepth: 2, MaxItems: 500, MaxBytes: 4096));
        var dictResult = LiveObjectInspector.Inspect("map.LargeDict", _roots, new InspectOptions(MaxDepth: 2, MaxItems: 10, MaxBytes: 4096));
        var wideResult = LiveObjectInspector.Inspect("map.Wide", _roots, new InspectOptions(MaxDepth: 2, MaxItems: 10, MaxBytes: 4096));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(listResult.GetProperty("max_items").GetInt32(), Is.EqualTo(LiveObjectInspector.HardMaxItems));
            Assert.That(listResult.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(listResult.GetProperty("left_out").GetInt32(), Is.GreaterThanOrEqualTo(150));
            Assert.That(Encoding.UTF8.GetByteCount(listResult.GetRawText()), Is.LessThanOrEqualTo(4096));

            Assert.That(dictResult.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(dictResult.GetProperty("left_out").GetInt32(), Is.EqualTo(30));

            Assert.That(wideResult.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(wideResult.GetProperty("left_out").GetInt32(), Is.EqualTo(15));
        }
    }

    [Test]
    public void Inspect_enforces_max_bytes_hard_cap_4096_and_custom_smaller_cap()
    {
        var cappedDefault = LiveObjectInspector.Inspect(
            "map.HugeList",
            _roots,
            new InspectOptions(MaxDepth: 2, MaxItems: 50, MaxBytes: 999999));

        var cappedSmall = LiveObjectInspector.Inspect(
            "map.HugeList",
            _roots,
            new InspectOptions(MaxDepth: 2, MaxItems: 20, MaxBytes: 512));

        using (Assert.EnterMultipleScope())
        {
            var defaultBytes = Encoding.UTF8.GetByteCount(cappedDefault.GetRawText());
            var smallBytes = Encoding.UTF8.GetByteCount(cappedSmall.GetRawText());

            Assert.That(defaultBytes, Is.LessThanOrEqualTo(4096), $"Default/hard cap exceeded: {defaultBytes} B");
            Assert.That(cappedDefault.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(cappedDefault.GetProperty("left_out").GetInt32(), Is.GreaterThan(0));

            Assert.That(smallBytes, Is.LessThanOrEqualTo(512), $"Small cap exceeded: {smallBytes} B");
            Assert.That(cappedSmall.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(cappedSmall.GetProperty("left_out").GetInt32(), Is.GreaterThan(0));
        }
    }

    [Test]
    public void Inspect_resolves_static_comp_pawn_thing_and_def_paths()
    {
        var staticTypeName = typeof(SampleStaticHolder).FullName!;
        var staticRoot = LiveObjectInspector.Inspect($"static:{staticTypeName}", _roots);
        var staticNested = LiveObjectInspector.Inspect($"static:{staticTypeName}.Child.Label", _roots);
        var gameComp = LiveObjectInspector.Inspect("game.comp:SampleGameComp.Tag", _roots);
        var mapComp = LiveObjectInspector.Inspect("map.comp:SampleMapComp.AlertLevel", _roots);
        var pawnComp = LiveObjectInspector.Inspect("pawn:Bob.comp:SamplePowerComp._secretMode", _roots);
        var thingComp = LiveObjectInspector.Inspect("thing:42.comp:SamplePowerComp.PowerOutput", _roots);
        var defStat = LiveObjectInspector.Inspect("def:Steel.statBases[MaxHitPoints]", _roots);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(staticRoot.GetProperty("value").GetProperty("StaticTag").GetString(), Is.EqualTo("subcore-static-ok"));
            Assert.That(staticRoot.GetProperty("value").GetProperty("StaticCount").GetInt32(), Is.EqualTo(99));
            Assert.That(staticNested.GetProperty("value").GetString(), Is.EqualTo("nested-static-value"));
            Assert.That(gameComp.GetProperty("value").GetString(), Is.EqualTo("game-comp-ok"));
            Assert.That(mapComp.GetProperty("value").GetInt32(), Is.EqualTo(3));
            Assert.That(pawnComp.GetProperty("value").GetString(), Is.EqualTo("overdrive"));
            Assert.That(thingComp.GetProperty("value").GetDouble(), Is.EqualTo(1250.0));
            Assert.That(defStat.GetProperty("value").GetDouble(), Is.EqualTo(100.0));
        }
    }

    [Test]
    public void Eval_supports_member_chains_linq_queries_comp_and_readonly_getters()
    {
        var countAlive = LiveExpressionEvaluator.Evaluate("map.Pawns.Where(p => !p.Dead).Count()", _roots);
        var names = LiveExpressionEvaluator.Evaluate("map.Pawns.Where(p => !p.Dead).Select(p => p.LabelShort)", _roots);
        var firstAlive = LiveExpressionEvaluator.Evaluate("map.Pawns.First(p => p.HitPoints > 90).LabelShort", _roots);
        var steelSum = LiveExpressionEvaluator.Evaluate("map.Things.Where(t => t.def.defName == \"Steel\").Sum(t => t.stackCount)", _roots);
        var compGetter = LiveExpressionEvaluator.Evaluate("game.comp:SampleGameComp.GetScore()", _roots);
        var pawnGetter = LiveExpressionEvaluator.Evaluate("pawn:Bob.IsHealthy()", _roots);
        var staticEval = LiveExpressionEvaluator.Evaluate($"static:{typeof(SampleStaticHolder).FullName}.StaticCount + 1", _roots);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(countAlive.GetProperty("value").GetInt32(), Is.EqualTo(2));
            Assert.That(names.GetProperty("value").EnumerateArray().Select(e => e.GetString()).ToArray(), Is.EqualTo(new[] { "Bob", "Eve" }));
            Assert.That(firstAlive.GetProperty("value").GetString(), Is.EqualTo("Bob"));
            Assert.That(steelSum.GetProperty("value").GetDouble(), Is.EqualTo(100.0));
            Assert.That(compGetter.GetProperty("value").GetInt32(), Is.EqualTo(77));
            Assert.That(pawnGetter.GetProperty("value").GetBoolean(), Is.True);
            Assert.That(staticEval.GetProperty("value").GetDouble(), Is.EqualTo(100.0));
        }
    }

    [TestCase("pawn:Bob.HitPoints = 1")]
    [TestCase("pawn:Bob.HitPoints += 10")]
    [TestCase("pawn:Bob.HitPoints++")]
    [TestCase("pawn:Bob.Kill()")]
    [TestCase("pawn:Bob.MutateState()")]
    [TestCase("pawn:Bob.SetHealth(1)")]
    [TestCase("map.Pawns.Clear()")]
    [TestCase("new Object()")]
    [TestCase("map.Pawns.Count(); map.Things.Count()")]
    [TestCase("static:System.IO.File.ReadAllText(\"/etc/passwd\")")]
    [TestCase("static:System.Diagnostics.Process.Start(\"ls\")")]
    [TestCase("static:System.Diagnostics.Stopwatch.GetTimestamp()")]
    [TestCase("static:System.Linq.Expressions.Expression.Empty()")]
    [TestCase("static:System.Environment.Exit(0)")]
    [TestCase("game.GetType()")]
    [TestCase("pawn:Bob.GetOrAddTag()")]
    [TestCase("pawn:Bob.GetOrGenerateId()")]
    [TestCase("pawn:Bob.FindOrCreateSlot()")]
    [TestCase("pawn:Bob.GetUniqueLoadID()")]
    [TestCase("pawn:Bob.GetPrivateSecret()")]
    [TestCase("map.EmptyProcesses")]
    [TestCase("map.ProcessList")]
    [TestCase("map.MixedObjects[0]")]
    [TestCase("map.MixedObjects[1]")]
    [TestCase("map.MixedObjects.First()")]
    [TestCase("map.MixedObjects.Where(x => true)")]
    [TestCase("map.MixedObjects.Select(x => x)")]
    [TestCase("map.MixedObjects.Take(1)")]
    public void Eval_rejects_mutating_and_unsafe_expressions(string unsafeExpr)
    {
        var bobBefore = (_map.Pawns[0].Dead, _map.Pawns[0].HitPoints, _map.Pawns.Count);

        var ex = Assert.Throws<LinkTransportException>(() => LiveExpressionEvaluator.Evaluate(unsafeExpr, _roots));
        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_map.Pawns[0].Dead, Is.EqualTo(bobBefore.Dead));
            Assert.That(_map.Pawns[0].HitPoints, Is.EqualTo(bobBefore.HitPoints));
            Assert.That(_map.Pawns.Count, Is.EqualTo(bobBefore.Count));
        }
    }

    [Test]
    public void Eval_enforces_max_bytes_cap_on_large_results()
    {
        var result = LiveExpressionEvaluator.Evaluate("map.HugeList", _roots, new EvalOptions(MaxBytes: 1024));
        var bytes = Encoding.UTF8.GetByteCount(result.GetRawText());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bytes, Is.LessThanOrEqualTo(1024));
            Assert.That(result.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(result.GetProperty("left_out").GetInt32(), Is.GreaterThan(0));
        }
    }

    [Test]
    public void Inspect_handles_null_static_member_throwing_enumerators_and_shadowed_properties()
    {
        var nullStatic = LiveObjectInspector.Inspect($"static:{typeof(SampleStaticHolder).FullName}::NullMember", _roots);
        var nullStaticShort = LiveObjectInspector.Inspect("static:SampleStaticHolder::NullMember", _roots);
        var brokenList = LiveObjectInspector.Inspect("map.BrokenList", _roots);
        var brokenMidList = LiveObjectInspector.Inspect("map.BrokenMidList", _roots);
        var shadowedInstance = LiveObjectInspector.Inspect("map.Shadowed.Value", _roots);
        var shadowedStatic = LiveObjectInspector.Inspect($"static:{typeof(DerivedStaticHolder).FullName}.ShadowedProp", _roots);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nullStatic.GetProperty("type").GetString(), Is.EqualTo("null"));
            Assert.That(nullStatic.GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(nullStaticShort.GetProperty("type").GetString(), Is.EqualTo("null"));
            Assert.That(nullStaticShort.GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));

            Assert.That(brokenList.GetProperty("value").GetString(), Is.EqualTo("<error:ObjectDisposedException>"));
            Assert.That(brokenMidList.GetProperty("value").GetProperty("$error").GetString(), Is.EqualTo("<error:InvalidOperationException>"));
            Assert.That(brokenMidList.GetProperty("value").GetProperty("$items")[0].GetString(), Is.EqualTo("first"));

            Assert.That(shadowedInstance.GetProperty("value").GetString(), Is.EqualTo("derived"));
            Assert.That(shadowedStatic.GetProperty("value").GetString(), Is.EqualTo("derived-static"));
        }
    }

    [Test]
    public void Eval_preserves_string_index_keys_and_validates_take_skip_arguments()
    {
        var strKey = LiveExpressionEvaluator.Evaluate("map.MixedKeyDict[\"0\"]", _roots);
        var intKey = LiveExpressionEvaluator.Evaluate("map.MixedKeyDict[0]", _roots);

        var badTake = Assert.Throws<LinkTransportException>(() => LiveExpressionEvaluator.Evaluate("map.Pawns.Take(\"abc\")", _roots));
        var badSkip = Assert.Throws<LinkTransportException>(() => LiveExpressionEvaluator.Evaluate("map.Pawns.Skip(\"abc\")", _roots));
        var overflowTake = Assert.Throws<LinkTransportException>(() => LiveExpressionEvaluator.Evaluate("map.Pawns.Take(999999999999)", _roots));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(strKey.GetProperty("value").GetString(), Is.EqualTo("str-zero"));
            Assert.That(intKey.GetProperty("value").GetString(), Is.EqualTo("int-zero"));
            Assert.That(badTake?.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
            Assert.That(badSkip?.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
            Assert.That(overflowTake?.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
        }
    }

    [TestCase("map.Pawns.Where(123)", "Where")]
    [TestCase("map.Pawns.Select(\"abc\")", "Select")]
    [TestCase("map.Pawns.Count(true)", "Count")]
    [TestCase("map.Pawns.Any(42)", "Any")]
    [TestCase("map.Pawns.All(1)", "All")]
    [TestCase("map.Pawns.First(123)", "First")]
    [TestCase("map.Pawns.FirstOrDefault(123)", "FirstOrDefault")]
    [TestCase("map.Pawns.Last(123)", "Last")]
    [TestCase("map.Pawns.LastOrDefault(123)", "LastOrDefault")]
    [TestCase("map.Things.Sum(5)", "Sum")]
    [TestCase("map.Things.Min(5)", "Min")]
    [TestCase("map.Things.Max(5)", "Max")]
    public void Eval_rejects_non_lambda_collection_operator_arguments(string expr, string expectedOpName)
    {
        var ex = Assert.Throws<LinkTransportException>(() => LiveExpressionEvaluator.Evaluate(expr, _roots));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Is.Not.Null);
            Assert.That(ex!.Code, Is.EqualTo(LinkErrorCodes.InvalidParams));
            Assert.That(ex.Message, Does.Contain(expectedOpName));
        }
    }

    [Test]
    public void Trace_handles_byref_return_and_enforce_max_bytes_keeps_calls_array()
    {
        var byRefTarget = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.GetRefSlot)}";
        using (var session = LiveTraceEngine.StartTrace(byRefTarget, new TraceOptions(Limit: 1, TimeoutMs: 5000)))
        {
            ref var slot = ref TraceTargetFixture.GetRefSlot(3);
            var captured = slot;
            var res = session.CompleteAndBuildResult();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(captured, Is.GreaterThanOrEqualTo(10));
                Assert.That(res.GetProperty("unpatched").GetBoolean(), Is.True);
                Assert.That(Harmony.HasAnyPatches(session.HarmonyId), Is.False);
                Assert.That(res.GetProperty("calls").ValueKind, Is.EqualTo(JsonValueKind.Array));
                Assert.That(res.GetProperty("calls").GetArrayLength(), Is.EqualTo(1));
                Assert.That(res.GetProperty("calls")[0].TryGetProperty("return", out _), Is.False);
            }
        }

        var manyCalls = new JsonArray();
        for (var i = 0; i < 300; i++)
        {
            manyCalls.Add(new JsonObject
            {
                ["timestamp_ms"] = i,
                ["duration_ms"] = 0.5,
                ["args"] = new JsonArray("arg-" + new string('x', 20)),
            });
        }

        var pass2Envelope = new JsonObject
        {
            ["target"] = "T.M()",
            ["harmony_loaded"] = true,
            ["unpatched"] = true,
            ["timed_out"] = false,
            ["limit_reached"] = true,
            ["elapsed_ms"] = 1.0,
            ["total_observed"] = 300,
            ["left_out"] = 0,
            ["truncated"] = false,
            ["calls"] = manyCalls,
        };

        var cappedPass2 = LiveObjectInspector.EnforceMaxBytes(pass2Envelope, "calls", 256);

        var pass3Envelope = new JsonObject
        {
            ["target"] = new string('T', 300),
            ["left_out"] = 0,
            ["truncated"] = false,
            ["calls"] = new JsonArray(new JsonObject { ["timestamp_ms"] = 1 }),
        };

        var cappedPass3 = LiveObjectInspector.EnforceMaxBytes(pass3Envelope, "calls", 256);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Encoding.UTF8.GetByteCount(cappedPass2.GetRawText()), Is.LessThanOrEqualTo(256));
            Assert.That(cappedPass2.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(cappedPass2.GetProperty("left_out").GetInt32(), Is.EqualTo(300));
            Assert.That(cappedPass2.GetProperty("calls").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(cappedPass2.GetProperty("calls").GetArrayLength(), Is.EqualTo(0));

            Assert.That(Encoding.UTF8.GetByteCount(cappedPass3.GetRawText()), Is.LessThanOrEqualTo(256));
            Assert.That(cappedPass3.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(cappedPass3.GetProperty("calls").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(cappedPass3.GetProperty("calls").GetArrayLength(), Is.EqualTo(0));
        }
    }

    [Test]
    public void Trace_captures_args_returns_exceptions_and_auto_unpatches_at_limit()
    {
        var target = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.Compute)}";
        using var session = LiveTraceEngine.StartTrace(target, new TraceOptions(Limit: 3, TimeoutMs: 5000, MaxBytes: 4096));

        Assert.That(Harmony.HasAnyPatches(session.HarmonyId), Is.True);

        var r1 = TraceTargetFixture.Compute(2, "hi");
        var r2 = TraceTargetFixture.Compute(5, "abc");
        var thrown = Assert.Throws<InvalidOperationException>(() => TraceTargetFixture.Compute(-1, "bad"));
        var r4 = TraceTargetFixture.Compute(9, "extra");

        Assert.That(session.IsLimitReached, Is.True);
        var result = session.CompleteAndBuildResult();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(r1, Is.EqualTo(22));
            Assert.That(r2, Is.EqualTo(53));
            Assert.That(thrown?.Message, Is.EqualTo("negative x"));
            Assert.That(r4, Is.EqualTo(95));

            Assert.That(session.Unpatched, Is.True);
            Assert.That(Harmony.HasAnyPatches(session.HarmonyId), Is.False, "Harmony tracepoint must auto-unpatch.");

            Assert.That(result.GetProperty("unpatched").GetBoolean(), Is.True);
            Assert.That(result.GetProperty("limit_reached").GetBoolean(), Is.True);
            Assert.That(result.GetProperty("total_observed").GetInt32(), Is.EqualTo(4));
            Assert.That(result.GetProperty("left_out").GetInt32(), Is.EqualTo(1));

            var calls = result.GetProperty("calls");
            Assert.That(calls.GetArrayLength(), Is.EqualTo(3));

            Assert.That(calls[0].GetProperty("args")[0].GetString(), Is.EqualTo("2"));
            Assert.That(calls[0].GetProperty("args")[1].GetString(), Is.EqualTo("hi"));
            Assert.That(calls[0].GetProperty("return").GetString(), Is.EqualTo("22"));
            Assert.That(calls[0].GetProperty("duration_ms").GetDouble(), Is.GreaterThanOrEqualTo(0));

            Assert.That(calls[2].GetProperty("exception").GetString(), Does.Contain("InvalidOperationException"));
            Assert.That(Encoding.UTF8.GetByteCount(result.GetRawText()), Is.LessThanOrEqualTo(4096));
        }
    }

    [Test]
    public void Trace_supports_void_methods_overload_disambiguation_and_timeout_auto_unpatch()
    {
        var voidTarget = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.NotifyVoid)}";
        using (var session = LiveTraceEngine.StartTrace(voidTarget, new TraceOptions(Limit: 10, TimeoutMs: 60)))
        {
            TraceTargetFixture.NotifyVoid("hello");
            Assert.That(() => session.IsTimedOut, Is.True.After(5000, 10));
            var res = session.CompleteAndBuildResult();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(res.GetProperty("timed_out").GetBoolean(), Is.True);
                Assert.That(res.GetProperty("unpatched").GetBoolean(), Is.True);
                Assert.That(res.GetProperty("calls").GetArrayLength(), Is.EqualTo(1));
                Assert.That(Harmony.HasAnyPatches(session.HarmonyId), Is.False);
            }
        }

        var ambiguousTarget = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.Overloaded)}";
        var ex = Assert.Throws<LinkTransportException>(() => LiveTraceEngine.ResolveTargetMethod(ambiguousTarget));
        Assert.That(ex!.Message, Does.Contain("Ambiguous"));

        var disambiguated = $"{ambiguousTarget}(int)";
        using (var session = LiveTraceEngine.StartTrace(disambiguated, new TraceOptions(Limit: 1, TimeoutMs: 5000)))
        {
            Assert.That(TraceTargetFixture.Overloaded(41), Is.EqualTo(42));
            var res = session.CompleteAndBuildResult();
            Assert.That(res.GetProperty("calls")[0].GetProperty("return").GetString(), Is.EqualTo("42"));
            Assert.That(Harmony.HasAnyPatches(session.HarmonyId), Is.False);
        }
    }

    [Test]
    public void Trace_recursive_calls_hitting_limit_preserve_outer_frames_and_return_values()
    {
        var recursiveTarget = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.RecursiveBranch)}";

        using (var fullSession = LiveTraceEngine.StartTrace(recursiveTarget, new TraceOptions(Limit: 10, TimeoutMs: 5000)))
        {
            var fullValue = TraceTargetFixture.RecursiveBranch(1, 0);
            var fullResult = fullSession.CompleteAndBuildResult();
            var fullCalls = fullResult.GetProperty("calls");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(fullValue, Is.EqualTo(3));
                Assert.That(fullResult.GetProperty("unpatched").GetBoolean(), Is.True);
                Assert.That(fullResult.GetProperty("total_observed").GetInt32(), Is.EqualTo(3));
                Assert.That(fullCalls.GetArrayLength(), Is.EqualTo(3));

                Assert.That(fullCalls[0].GetProperty("args")[0].GetString(), Is.EqualTo("0"));
                Assert.That(fullCalls[0].GetProperty("args")[1].GetString(), Is.EqualTo("1"));
                Assert.That(fullCalls[0].GetProperty("return").GetString(), Is.EqualTo("1"));

                Assert.That(fullCalls[1].GetProperty("args")[0].GetString(), Is.EqualTo("0"));
                Assert.That(fullCalls[1].GetProperty("args")[1].GetString(), Is.EqualTo("2"));
                Assert.That(fullCalls[1].GetProperty("return").GetString(), Is.EqualTo("2"));

                Assert.That(fullCalls[2].GetProperty("args")[0].GetString(), Is.EqualTo("1"));
                Assert.That(fullCalls[2].GetProperty("args")[1].GetString(), Is.EqualTo("0"));
                Assert.That(fullCalls[2].GetProperty("return").GetString(), Is.EqualTo("3"));
            }
        }

        using (var limitedSession = LiveTraceEngine.StartTrace(recursiveTarget, new TraceOptions(Limit: 2, TimeoutMs: 5000)))
        {
            var limitedValue = TraceTargetFixture.RecursiveBranch(2, 0);
            var limitedResult = limitedSession.CompleteAndBuildResult();
            var limitedCalls = limitedResult.GetProperty("calls");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(limitedValue, Is.EqualTo(66));
                Assert.That(limitedResult.GetProperty("limit_reached").GetBoolean(), Is.True);
                Assert.That(limitedResult.GetProperty("unpatched").GetBoolean(), Is.True);
                Assert.That(limitedResult.GetProperty("total_observed").GetInt32(), Is.EqualTo(7));
                Assert.That(limitedResult.GetProperty("left_out").GetInt32(), Is.EqualTo(5));
                Assert.That(limitedCalls.GetArrayLength(), Is.EqualTo(2));

                Assert.That(limitedCalls[0].GetProperty("args")[0].GetString(), Is.EqualTo("0"));
                Assert.That(limitedCalls[0].GetProperty("args")[1].GetString(), Is.EqualTo("11"));
                Assert.That(limitedCalls[0].GetProperty("return").GetString(), Is.EqualTo("11"));

                Assert.That(limitedCalls[1].GetProperty("args")[0].GetString(), Is.EqualTo("0"));
                Assert.That(limitedCalls[1].GetProperty("args")[1].GetString(), Is.EqualTo("12"));
                Assert.That(limitedCalls[1].GetProperty("return").GetString(), Is.EqualTo("12"));
                Assert.That(Harmony.HasAnyPatches(limitedSession.HarmonyId), Is.False);
            }
        }

        var computeTarget = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.Compute)}";
        using (var followUpSession = LiveTraceEngine.StartTrace(computeTarget, new TraceOptions(Limit: 1, TimeoutMs: 5000)))
        {
            var value = TraceTargetFixture.Compute(3, "ok");
            var followUpResult = followUpSession.CompleteAndBuildResult();
            var followUpCalls = followUpResult.GetProperty("calls");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(value, Is.EqualTo(32));
                Assert.That(followUpCalls.GetArrayLength(), Is.EqualTo(1));
                Assert.That(followUpCalls[0].GetProperty("args")[0].GetString(), Is.EqualTo("3"));
                Assert.That(followUpCalls[0].GetProperty("args")[1].GetString(), Is.EqualTo("ok"));
                Assert.That(followUpCalls[0].GetProperty("return").GetString(), Is.EqualTo("32"));
                Assert.That(Harmony.HasAnyPatches(followUpSession.HarmonyId), Is.False);
            }
        }
    }

    [Test]
    public async Task Unix_socket_round_trips_for_inspect_eval_trace_via_client_cli_and_mcp()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "inspect-trace");
        var recorded = new ConcurrentQueue<(string Method, JsonElement? Params)>();

        using var transport = new LinkSocketTransport(
            socketPath,
            (req, _) =>
            {
                JsonElement? cloned = req.Params is { } p ? p.Clone() : null;
                recorded.Enqueue((req.Method, cloned));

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
                            LinkMethods.StateInspect,
                            LinkMethods.StateEval,
                            LinkMethods.StateTrace,
                        ]),
                    LinkMethods.StateInspect => LiveObjectInspector.Inspect(
                        cloned!.Value.GetProperty("path").GetString()!,
                        _roots,
                        new InspectOptions(
                            MaxDepth: cloned.Value.TryGetProperty("max_depth", out var d) ? d.GetInt32() : LiveObjectInspector.DefaultMaxDepth,
                            MaxItems: cloned.Value.TryGetProperty("max_items", out var l) ? l.GetInt32() : LiveObjectInspector.DefaultMaxItems,
                            MaxBytes: cloned.Value.TryGetProperty("max_bytes", out var b) ? b.GetInt32() : LiveObjectInspector.DefaultMaxBytes)),
                    LinkMethods.StateEval => LiveExpressionEvaluator.Evaluate(
                        cloned!.Value.GetProperty("expr").GetString()!,
                        _roots,
                        new EvalOptions(
                            MaxBytes: cloned.Value.TryGetProperty("max_bytes", out var b) ? b.GetInt32() : LiveObjectInspector.DefaultMaxBytes)),
                    LinkMethods.StateTrace => RunMockTrace(cloned!.Value),
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };

                return Task.FromResult<object?>(result);
            });
        transport.Start();

        await using (var client = await LinkClient.ConnectAsync(socketPath))
        {
            var inspectRes = await client.CallAsync(LinkMethods.StateInspect, new { path = "game.comp:SampleGameComp.Tag", max_depth = 2, max_items = 10, max_bytes = 2048 });
            var evalRes = await client.CallAsync(LinkMethods.StateEval, new { expr = "map.Pawns.Where(p => !p.Dead).Count()", max_bytes = 2048 });
            var traceRes = await client.CallAsync(LinkMethods.StateTrace, new { target = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.Compute)}", limit = 2, timeout_ms = 500 });

            using (Assert.EnterMultipleScope())
            {
                Assert.That(inspectRes.GetProperty("value").GetString(), Is.EqualTo("game-comp-ok"));
                Assert.That(evalRes.GetProperty("value").GetInt32(), Is.EqualTo(2));
                Assert.That(traceRes.GetProperty("unpatched").GetBoolean(), Is.True);
                Assert.That(traceRes.GetProperty("calls").GetArrayLength(), Is.EqualTo(2));
            }
        }

        var (inspectCode, inspectOut, _) = await InvokeCliAsync(
            ["link", "--socket", socketPath, "--json", "inspect", "pawn:Bob.comp:SamplePowerComp.PowerOutput", "--depth", "3", "--limit", "15", "--max-bytes", "2048"]);
        var (evalCode, evalOut, _) = await InvokeCliAsync(
            ["link", "--socket", socketPath, "--json", "eval", "map.Things.Where(t => t.def.defName == \"Steel\").Sum(t => t.stackCount)", "--max-bytes", "2048"]);
        var (traceCode, traceOut, _) = await InvokeCliAsync(
            ["link", "--socket", socketPath, "--json", "trace", $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.Compute)}", "--limit", "2", "--timeout-ms", "500"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(inspectCode, Is.EqualTo(0));
            using var inspectJson = JsonDocument.Parse(inspectOut);
            Assert.That(inspectJson.RootElement.GetProperty("value").GetDouble(), Is.EqualTo(1250.0));

            Assert.That(evalCode, Is.EqualTo(0));
            using var evalJson = JsonDocument.Parse(evalOut);
            Assert.That(evalJson.RootElement.GetProperty("value").GetDouble(), Is.EqualTo(100.0));

            Assert.That(traceCode, Is.EqualTo(0));
            using var traceJson = JsonDocument.Parse(traceOut);
            Assert.That(traceJson.RootElement.GetProperty("unpatched").GetBoolean(), Is.True);
            Assert.That(traceJson.RootElement.GetProperty("calls").GetArrayLength(), Is.EqualTo(2));
        }

        using var fakeGame = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(fakeGame.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(fakeGame.Temp, "projects")).FullName;

        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var mcpTransport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-inspect-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = fakeGame.Temp,
                ["XDG_CONFIG_HOME"] = Path.Combine(fakeGame.Temp, "config"),
                ["XDG_CACHE_HOME"] = fakeGame.Temp,
                ["XDG_RUNTIME_DIR"] = fakeGame.Temp,
                ["SUBCORE_GAME_DIR"] = fakeGame.Folder,
                ["SUBCORE_MODS_DIR"] = modsDir,
                ["SUBCORE_PROJECTS_DIR"] = projectsDir,
            },
        });

        await using var mcpClient = await McpClient.CreateAsync(mcpTransport);

        var mcpInspect = await CallMcpJsonAsync(mcpClient, "subcore_link_read", new Dictionary<string, object?>
        {
            ["action"] = "inspect",
            ["socket"] = socketPath,
            ["field"] = "game.comp:SampleGameComp.Tag",
            ["depth"] = 2,
            ["limit"] = 10,
            ["max_bytes"] = 2048,
        });

        var mcpEval = await CallMcpJsonAsync(mcpClient, "subcore_link_read", new Dictionary<string, object?>
        {
            ["action"] = "eval",
            ["socket"] = socketPath,
            ["field"] = "map.Pawns.Where(p => !p.Dead).Count()",
            ["max_bytes"] = 2048,
        });

        var mcpTrace = await CallMcpJsonAsync(mcpClient, "subcore_link_read", new Dictionary<string, object?>
        {
            ["action"] = "trace",
            ["socket"] = socketPath,
            ["filter"] = $"{typeof(TraceTargetFixture).FullName}.{nameof(TraceTargetFixture.Compute)}",
            ["limit"] = 2,
            ["timeout_ms"] = 500,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(mcpInspect.GetProperty("ok").GetBoolean(), Is.True, mcpInspect.ToString());
            Assert.That(mcpInspect.GetProperty("action").GetString(), Is.EqualTo("inspect"));
            Assert.That(mcpInspect.GetProperty("result").GetProperty("value").GetString(), Is.EqualTo("game-comp-ok"));

            Assert.That(mcpEval.GetProperty("ok").GetBoolean(), Is.True, mcpEval.ToString());
            Assert.That(mcpEval.GetProperty("action").GetString(), Is.EqualTo("eval"));
            Assert.That(mcpEval.GetProperty("result").GetProperty("value").GetInt32(), Is.EqualTo(2));

            Assert.That(mcpTrace.GetProperty("ok").GetBoolean(), Is.True, mcpTrace.ToString());
            Assert.That(mcpTrace.GetProperty("action").GetString(), Is.EqualTo("trace"));
            Assert.That(mcpTrace.GetProperty("result").GetProperty("unpatched").GetBoolean(), Is.True);
            Assert.That(mcpTrace.GetProperty("result").GetProperty("calls").GetArrayLength(), Is.EqualTo(2));
        }
    }

    private static JsonElement RunMockTrace(JsonElement parameters)
    {
        var target = parameters.GetProperty("target").GetString()!;
        var limit = parameters.TryGetProperty("limit", out var l) ? l.GetInt32() : 2;
        var timeoutMs = parameters.TryGetProperty("timeout_ms", out var t) ? t.GetInt32() : 1000;
        var maxBytes = parameters.TryGetProperty("max_bytes", out var b) ? b.GetInt32() : LiveObjectInspector.DefaultMaxBytes;

        using var session = LiveTraceEngine.StartTrace(target, new TraceOptions(limit, timeoutMs, maxBytes));
        for (var i = 0; i < limit; i++)
            _ = TraceTargetFixture.Compute(i + 1, "rpc");

        return session.CompleteAndBuildResult();
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> InvokeCliAsync(string[] args)
    {
        var root = new RootCommand("Test root");
        root.Options.Add(new Option<bool>("--json") { Recursive = true });
        root.Subcommands.Add(LinkCommand.Create());

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();

        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        try
        {
            var parseResult = root.Parse(args);
            var code = await parseResult.InvokeAsync().ConfigureAwait(false);
            return (code, outWriter.ToString(), errWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    private static async Task<JsonElement> CallMcpJsonAsync(
        McpClient client,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(toolName, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}
