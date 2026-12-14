using NUnit.Framework;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class DefFieldUsageTests
{
    private string _tempDir = null!;
    private string _sourceDir = null!;
    private string _symbolsDbPath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-def-usage-test-").FullName;
        _sourceDir = Path.Combine(_tempDir, "source");
        Directory.CreateDirectory(_sourceDir);
        _symbolsDbPath = Path.Combine(_tempDir, "symbols.db");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private SourceIndexHandle CreateHandle() =>
        new("test-build-1", _symbolsDbPath, _sourceDir, ModsSymbolsDbPath: null, EnsureTypeDecompiled: null);

    [Test]
    public void FindUsage_returns_direct_readers_and_one_step_property_and_helper_callers()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("Assembly-CSharp", "1.0.0.0", "mvid-1", "sha-1", "/game/Assembly-CSharp.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Def", "Assembly-CSharp", "Verse", "Def", "Verse.Def", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, "Assembly-CSharp/Verse/Def.cs", 1, 40),
                new TypeRow("T:Verse.ThingDef", "Assembly-CSharp", "Verse", "ThingDef", "Verse.ThingDef", TypeKinds.Class, "public", false, false, false, "T:Verse.Def", "[]", null, 2, "Assembly-CSharp/Verse/ThingDef.cs", 1, 100),
                new TypeRow("T:Verse.Thing", "Assembly-CSharp", "Verse", "Thing", "Verse.Thing", TypeKinds.Class, "public", false, false, false, null, "[]", null, 3, "Assembly-CSharp/Verse/Thing.cs", 1, 80),
                new TypeRow("T:RimWorld.TradeUtility", "Assembly-CSharp", "RimWorld", "TradeUtility", "RimWorld.TradeUtility", TypeKinds.Class, "public", false, false, true, null, "[]", null, 4, "Assembly-CSharp/RimWorld/TradeUtility.cs", 1, 60),
                new TypeRow("T:RimWorld.CaravanFormingUtility", "Assembly-CSharp", "RimWorld", "CaravanFormingUtility", "RimWorld.CaravanFormingUtility", TypeKinds.Class, "public", false, false, true, null, "[]", null, 5, "Assembly-CSharp/RimWorld/CaravanFormingUtility.cs", 1, 60),
                new TypeRow("T:RimWorld.TraderStockGenerator", "Assembly-CSharp", "RimWorld", "TraderStockGenerator", "RimWorld.TraderStockGenerator", TypeKinds.Class, "public", false, false, false, null, "[]", null, 6, "Assembly-CSharp/RimWorld/TraderStockGenerator.cs", 1, 60)
            };

            var members = new[]
            {
                new MemberRow("F:Verse.ThingDef.tradeability", "T:Verse.ThingDef", "Assembly-CSharp", MemberKinds.Field, "tradeability", "Tradeability tradeability", "T:RimWorld.Tradeability", "Tradeability", "public", false, false, false, false, 10, null, "Assembly-CSharp/Verse/ThingDef.cs", 12, 12),
                // Direct readers: property getter, helper method on ThingDef, lifecycle method (should NOT propagate), and a direct consumer
                new MemberRow("M:Verse.Thing.get_Tradeability", "T:Verse.Thing", "Assembly-CSharp", MemberKinds.Method, "get_Tradeability", "Tradeability get_Tradeability()", "T:RimWorld.Tradeability", "Tradeability", "public", false, true, false, false, 11, null, "Assembly-CSharp/Verse/Thing.cs", 20, 22),
                new MemberRow("M:Verse.ThingDef.EverStorable(System.Boolean)", "T:Verse.ThingDef", "Assembly-CSharp", MemberKinds.Method, "EverStorable", "bool EverStorable(bool willMinifyIfPossible)", "T:System.Boolean", "bool", "public", false, false, false, false, 12, null, "Assembly-CSharp/Verse/ThingDef.cs", 30, 42),
                new MemberRow("M:Verse.ThingDef.ConfigErrors", "T:Verse.ThingDef", "Assembly-CSharp", MemberKinds.Method, "ConfigErrors", "IEnumerable<string> ConfigErrors()", "T:System.Collections.Generic.IEnumerable{System.String}", "IEnumerable<string>", "public", false, true, true, false, 13, null, "Assembly-CSharp/Verse/ThingDef.cs", 45, 55),
                new MemberRow("M:RimWorld.TradeUtility.EverPlayerSellable(Verse.ThingDef)", "T:RimWorld.TradeUtility", "Assembly-CSharp", MemberKinds.Method, "EverPlayerSellable", "bool EverPlayerSellable(ThingDef def)", "T:System.Boolean", "bool", "public", true, false, false, false, 14, null, "Assembly-CSharp/RimWorld/TradeUtility.cs", 15, 25),
                // 1-step callers of Thing.get_Tradeability and ThingDef.EverStorable
                new MemberRow("M:RimWorld.CaravanFormingUtility.CanFormCaravan(Verse.Thing)", "T:RimWorld.CaravanFormingUtility", "Assembly-CSharp", MemberKinds.Method, "CanFormCaravan", "bool CanFormCaravan(Thing t)", "T:System.Boolean", "bool", "public", true, false, false, false, 15, null, "Assembly-CSharp/RimWorld/CaravanFormingUtility.cs", 18, 28),
                new MemberRow("M:RimWorld.TraderStockGenerator.TryGenerate(Verse.ThingDef)", "T:RimWorld.TraderStockGenerator", "Assembly-CSharp", MemberKinds.Method, "TryGenerate", "bool TryGenerate(ThingDef def)", "T:System.Boolean", "bool", "public", false, false, false, false, 16, null, "Assembly-CSharp/RimWorld/TraderStockGenerator.cs", 22, 35),
                // Caller of ConfigErrors (should NOT be propagated)
                new MemberRow("M:Verse.Def.Validate", "T:Verse.Def", "Assembly-CSharp", MemberKinds.Method, "Validate", "void Validate()", "T:System.Void", "void", "public", false, false, false, false, 17, null, "Assembly-CSharp/Verse/Def.cs", 25, 30)
            };

            var edges = new[]
            {
                // Direct field_read edges
                new EdgeRow("M:Verse.Thing.get_Tradeability", "F:Verse.ThingDef.tradeability", EdgeKinds.FieldRead, null),
                new EdgeRow("M:Verse.ThingDef.EverStorable(System.Boolean)", "F:Verse.ThingDef.tradeability", EdgeKinds.FieldRead, null),
                new EdgeRow("M:Verse.ThingDef.ConfigErrors", "F:Verse.ThingDef.tradeability", EdgeKinds.FieldRead, null),
                new EdgeRow("M:RimWorld.TradeUtility.EverPlayerSellable(Verse.ThingDef)", "F:Verse.ThingDef.tradeability", EdgeKinds.FieldRead, "<>c__DisplayClass0"),
                // 1-step calls to wrappers
                new EdgeRow("M:RimWorld.CaravanFormingUtility.CanFormCaravan(Verse.Thing)", "M:Verse.Thing.get_Tradeability", EdgeKinds.CallVirt, null),
                new EdgeRow("M:RimWorld.TraderStockGenerator.TryGenerate(Verse.ThingDef)", "M:Verse.ThingDef.EverStorable(System.Boolean)", EdgeKinds.Call, null),
                // Direct reader also calls EverStorable -> must NOT be duplicated as indirect
                new EdgeRow("M:RimWorld.TradeUtility.EverPlayerSellable(Verse.ThingDef)", "M:Verse.ThingDef.EverStorable(System.Boolean)", EdgeKinds.Call, null),
                // Caller of excluded ConfigErrors -> must NOT appear
                new EdgeRow("M:Verse.Def.Validate", "M:Verse.ThingDef.ConfigErrors", EdgeKinds.CallVirt, null)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, edges, []);
        }

        var result = DefFieldUsageService.FindUsage(CreateHandle(), "ThingDef.tradeability");

        Assert.That(result.Ok, Is.True);
        Assert.That(result.ResolvedFieldId, Is.EqualTo("F:Verse.ThingDef.tradeability"));
        Assert.That(result.ResolvedFieldDisplay, Is.EqualTo("Verse.ThingDef.tradeability"));
        Assert.That(result.FieldType, Is.EqualTo("Tradeability"));
        Assert.That(result.DirectCount, Is.EqualTo(4));
        Assert.That(result.IndirectCount, Is.EqualTo(2));
        Assert.That(result.Total, Is.EqualTo(6));
        Assert.That(result.LeftOut, Is.EqualTo(0));
        Assert.That(result.Breakdown, Is.Null);
        Assert.That(result.Hint, Is.Null);

        // Direct readers come first, sorted alphabetically
        Assert.That(result.Results[0], Is.EqualTo("direct | RimWorld.TradeUtility.bool EverPlayerSellable(ThingDef def) via <>c__DisplayClass0 — RimWorld/TradeUtility.cs:15"));
        Assert.That(result.Results[1], Is.EqualTo("direct | Verse.Thing.Tradeability get_Tradeability() — Verse/Thing.cs:20"));
        Assert.That(result.Results[2], Is.EqualTo("direct | Verse.ThingDef.bool EverStorable(bool willMinifyIfPossible) — Verse/ThingDef.cs:30"));
        Assert.That(result.Results[3], Is.EqualTo("direct | Verse.ThingDef.IEnumerable<string> ConfigErrors() — Verse/ThingDef.cs:45"));

        // Indirect readers follow, sorted alphabetically, with friendly wrapper labels
        Assert.That(result.Results[4], Is.EqualTo("via Thing.Tradeability | RimWorld.CaravanFormingUtility.bool CanFormCaravan(Thing t) — RimWorld/CaravanFormingUtility.cs:18"));
        Assert.That(result.Results[5], Is.EqualTo("via ThingDef.EverStorable | RimWorld.TraderStockGenerator.bool TryGenerate(ThingDef def) — RimWorld/TraderStockGenerator.cs:22"));

        // Excluded lifecycle callers are absent and direct readers are not duplicated
        Assert.That(result.Results, Has.None.Matches<string>(r => r.Contains("Verse.Def.Validate")));
        Assert.That(result.Results.Count(r => r.Contains("EverPlayerSellable")), Is.EqualTo(1));
    }

    [Test]
    public void FindUsage_resolves_inherited_fields_and_load_aliases()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("Assembly-CSharp", "1.0.0.0", "mvid-1", "sha-1", "/game/Assembly-CSharp.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Def", "Assembly-CSharp", "Verse", "Def", "Verse.Def", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, "Assembly-CSharp/Verse/Def.cs", 1, 40),
                new TypeRow("T:Verse.ThingDef", "Assembly-CSharp", "Verse", "ThingDef", "Verse.ThingDef", TypeKinds.Class, "public", false, false, false, "T:Verse.Def", "[]", null, 2, "Assembly-CSharp/Verse/ThingDef.cs", 1, 100),
                new TypeRow("T:RimWorld.CompProperties_Power", "Assembly-CSharp", "RimWorld", "CompProperties_Power", "RimWorld.CompProperties_Power", TypeKinds.Class, "public", false, false, false, null, "[]", null, 3, "Assembly-CSharp/RimWorld/CompProperties_Power.cs", 1, 60)
            };

            var members = new[]
            {
                new MemberRow("F:Verse.Def.defName", "T:Verse.Def", "Assembly-CSharp", MemberKinds.Field, "defName", "string defName", "T:System.String", "string", "public", false, false, false, false, 10, null, "Assembly-CSharp/Verse/Def.cs", 8, 8),
                new MemberRow("F:RimWorld.CompProperties_Power.basePowerConsumption", "T:RimWorld.CompProperties_Power", "Assembly-CSharp", MemberKinds.Field, "basePowerConsumption", "float basePowerConsumption", "T:System.Single", "float", "public", false, false, false, false, 11, null, "Assembly-CSharp/RimWorld/CompProperties_Power.cs", 10, 10),
                new MemberRow("M:Verse.Def.ToString", "T:Verse.Def", "Assembly-CSharp", MemberKinds.Method, "ToString", "string ToString()", "T:System.String", "string", "public", false, true, true, false, 12, null, "Assembly-CSharp/Verse/Def.cs", 20, 24),
                new MemberRow("M:RimWorld.CompProperties_Power.get_PowerConsumption", "T:RimWorld.CompProperties_Power", "Assembly-CSharp", MemberKinds.Method, "get_PowerConsumption", "float get_PowerConsumption()", "T:System.Single", "float", "public", false, false, false, false, 13, null, "Assembly-CSharp/RimWorld/CompProperties_Power.cs", 20, 22)
            };

            var edges = new[]
            {
                new EdgeRow("M:Verse.Def.ToString", "F:Verse.Def.defName", EdgeKinds.FieldRead, null),
                new EdgeRow("M:RimWorld.CompProperties_Power.get_PowerConsumption", "F:RimWorld.CompProperties_Power.basePowerConsumption", EdgeKinds.FieldRead, null)
            };

            var attrs = new[]
            {
                new AttributeRow(
                    "F:RimWorld.CompProperties_Power.basePowerConsumption",
                    "member",
                    "T:Verse.LoadAliasAttribute",
                    """{"fixed":["powerConsumption"],"named":{}}""")
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, edges, attrs);
        }

        var handle = CreateHandle();

        // 1. Inherited field queried via derived type
        var inherited = DefFieldUsageService.FindUsage(handle, "ThingDef.defName");
        Assert.That(inherited.Ok, Is.True);
        Assert.That(inherited.ResolvedFieldId, Is.EqualTo("F:Verse.Def.defName"));
        Assert.That(inherited.ResolvedFieldDisplay, Is.EqualTo("Verse.Def.defName"));
        Assert.That(inherited.DirectCount, Is.EqualTo(1));
        Assert.That(inherited.Results[0], Does.Contain("Verse.Def.string ToString()"));

        // 2. [LoadAlias] resolution (case-insensitive)
        var viaAlias = DefFieldUsageService.FindUsage(handle, "CompProperties_Power.PowerConsumption");
        Assert.That(viaAlias.Ok, Is.True);
        Assert.That(viaAlias.ResolvedFieldId, Is.EqualTo("F:RimWorld.CompProperties_Power.basePowerConsumption"));
        Assert.That(viaAlias.ResolvedFieldDisplay, Is.EqualTo("RimWorld.CompProperties_Power.basePowerConsumption"));
        Assert.That(viaAlias.FieldType, Is.EqualTo("float"));
        Assert.That(viaAlias.DirectCount, Is.EqualTo(1));

        // 3. Canonical DocID resolution
        var viaDocId = DefFieldUsageService.FindUsage(handle, "F:Verse.Def.defName");
        Assert.That(viaDocId.Ok, Is.True);
        Assert.That(viaDocId.ResolvedFieldId, Is.EqualTo("F:Verse.Def.defName"));

        // 4. Missing field returns clean error + hint
        var missing = DefFieldUsageService.FindUsage(handle, "ThingDef.doesNotExist");
        Assert.That(missing.Ok, Is.False);
        Assert.That(missing.Error, Does.Contain("ThingDef.doesNotExist"));
        Assert.That(missing.Hint, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void FindUsage_applies_namespace_filter_caps_results_and_emits_breakdown()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("Assembly-CSharp", "1.0.0.0", "mvid-1", "sha-1", "/game/Assembly-CSharp.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.ThingDef", "Assembly-CSharp", "Verse", "ThingDef", "Verse.ThingDef", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, "Assembly-CSharp/Verse/ThingDef.cs", 1, 50),
                new TypeRow("T:RimWorld.Alpha", "Assembly-CSharp", "RimWorld", "Alpha", "RimWorld.Alpha", TypeKinds.Class, "public", false, false, false, null, "[]", null, 2, "Assembly-CSharp/RimWorld/Alpha.cs", 1, 50),
                new TypeRow("T:RimWorld.Planet.Beta", "Assembly-CSharp", "RimWorld.Planet", "Beta", "RimWorld.Planet.Beta", TypeKinds.Class, "public", false, false, false, null, "[]", null, 3, "Assembly-CSharp/RimWorld/Planet/Beta.cs", 1, 50),
                new TypeRow("T:Verse.AI.Gamma", "Assembly-CSharp", "Verse.AI", "Gamma", "Verse.AI.Gamma", TypeKinds.Class, "public", false, false, false, null, "[]", null, 4, "Assembly-CSharp/Verse/AI/Gamma.cs", 1, 50)
            };

            var members = new[]
            {
                new MemberRow("F:Verse.ThingDef.label", "T:Verse.ThingDef", "Assembly-CSharp", MemberKinds.Field, "label", "string label", "T:System.String", "string", "public", false, false, false, false, 10, null, "Assembly-CSharp/Verse/ThingDef.cs", 5, 5),
                new MemberRow("M:Verse.ThingDef.get_LabelCap", "T:Verse.ThingDef", "Assembly-CSharp", MemberKinds.Method, "get_LabelCap", "string get_LabelCap()", "T:System.String", "string", "public", false, false, false, false, 11, null, "Assembly-CSharp/Verse/ThingDef.cs", 12, 14),
                new MemberRow("M:RimWorld.Alpha.Read1", "T:RimWorld.Alpha", "Assembly-CSharp", MemberKinds.Method, "Read1", "void Read1()", "T:System.Void", "void", "public", false, false, false, false, 12, null, "Assembly-CSharp/RimWorld/Alpha.cs", 10, 12),
                new MemberRow("M:RimWorld.Alpha.Read2", "T:RimWorld.Alpha", "Assembly-CSharp", MemberKinds.Method, "Read2", "void Read2()", "T:System.Void", "void", "public", false, false, false, false, 13, null, "Assembly-CSharp/RimWorld/Alpha.cs", 14, 16),
                new MemberRow("M:RimWorld.Planet.Beta.UseLabel", "T:RimWorld.Planet.Beta", "Assembly-CSharp", MemberKinds.Method, "UseLabel", "void UseLabel()", "T:System.Void", "void", "public", false, false, false, false, 14, null, "Assembly-CSharp/RimWorld/Planet/Beta.cs", 20, 22),
                new MemberRow("M:Verse.AI.Gamma.Think", "T:Verse.AI.Gamma", "Assembly-CSharp", MemberKinds.Method, "Think", "void Think()", "T:System.Void", "void", "public", false, false, false, false, 15, null, "Assembly-CSharp/Verse/AI/Gamma.cs", 8, 12)
            };

            var edges = new[]
            {
                new EdgeRow("M:Verse.ThingDef.get_LabelCap", "F:Verse.ThingDef.label", EdgeKinds.FieldRead, null),
                new EdgeRow("M:RimWorld.Alpha.Read1", "F:Verse.ThingDef.label", EdgeKinds.FieldRead, null),
                new EdgeRow("M:RimWorld.Alpha.Read2", "F:Verse.ThingDef.label", EdgeKinds.FieldRead, null),
                new EdgeRow("M:Verse.AI.Gamma.Think", "F:Verse.ThingDef.label", EdgeKinds.FieldRead, null),
                // Indirect caller in RimWorld.Planet via Verse.ThingDef.get_LabelCap
                new EdgeRow("M:RimWorld.Planet.Beta.UseLabel", "M:Verse.ThingDef.get_LabelCap", EdgeKinds.Call, null)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, edges, []);
        }

        var handle = CreateHandle();

        // Namespace filter "RimWorld" includes RimWorld and RimWorld.Planet, excludes Verse and Verse.AI,
        // while still propagating through Verse.ThingDef.get_LabelCap!
        var capped = DefFieldUsageService.FindUsage(handle, "Verse.ThingDef.label", namespaceFilter: "RimWorld", limit: 2);

        Assert.That(capped.Ok, Is.True);
        Assert.That(capped.DirectCount, Is.EqualTo(2));
        Assert.That(capped.IndirectCount, Is.EqualTo(1));
        Assert.That(capped.Total, Is.EqualTo(3));
        Assert.That(capped.Results, Has.Count.EqualTo(2));
        Assert.That(capped.LeftOut, Is.EqualTo(1));
        Assert.That(capped.Breakdown, Is.EqualTo("RimWorld: 2, RimWorld.Planet: 1 | direct: 2, indirect: 1"));
        Assert.That(capped.Hint, Is.EqualTo("Showing 2 of 3 readers (1 omitted). Narrow with namespace_filter or inspect one reader with subcore_src(action='source')."));
    }
}
