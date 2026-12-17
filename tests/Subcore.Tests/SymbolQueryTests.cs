using NUnit.Framework;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class SymbolQueryTests
{
    private string _tempDir = null!;
    private string _sourceDir = null!;
    private string _symbolsDbPath = null!;
    private string _modsDbPath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-query-test-").FullName;
        _sourceDir = Path.Combine(_tempDir, "source");
        Directory.CreateDirectory(_sourceDir);
        _symbolsDbPath = Path.Combine(_tempDir, "symbols.db");
        _modsDbPath = Path.Combine(_tempDir, "mods-symbols.db");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private SourceIndexHandle CreateHandle(Func<string, string?>? ensureDecompiled = null, bool withModsPath = false) =>
        new("test-build-1", _symbolsDbPath, _sourceDir, withModsPath ? _modsDbPath : null, ensureDecompiled);

    [Test]
    public void Find_ranks_exact_matches_ahead_of_prefix_and_substring_and_filters_by_kind_and_namespace()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Alpha.Pawn", "GameAsm", "Alpha", "Pawn", "Alpha.Pawn", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, "Alpha/Pawn.cs", 1, 50),
                new TypeRow("T:Alpha.PawnTracker", "GameAsm", "Alpha", "PawnTracker", "Alpha.PawnTracker", TypeKinds.Class, "public", false, false, false, null, "[]", null, 2, "Alpha/PawnTracker.cs", 1, 40),
                new TypeRow("T:Beta.SubPawnManager", "GameAsm", "Beta", "SubPawnManager", "Beta.SubPawnManager", TypeKinds.Class, "public", false, false, false, null, "[]", null, 3, "Beta/SubPawnManager.cs", 1, 30)
            };

            var members = new[]
            {
                new MemberRow("M:Alpha.Pawn.Kill", "T:Alpha.Pawn", "GameAsm", MemberKinds.Method, "Kill", "void Kill()", "T:System.Void", "void", "public", false, true, false, false, 10, null, "Alpha/Pawn.cs", 12, 20),
                new MemberRow("M:Alpha.Pawn.PawnHelper", "T:Alpha.Pawn", "GameAsm", MemberKinds.Method, "PawnHelper", "void PawnHelper()", "T:System.Void", "void", "public", false, false, false, false, 11, null, "Alpha/Pawn.cs", 22, 28),
                new MemberRow("F:Alpha.Pawn.pawnId", "T:Alpha.Pawn", "GameAsm", MemberKinds.Field, "pawnId", "int pawnId", "T:System.Int32", "int", "public", false, false, false, false, 12, null, "Alpha/Pawn.cs", 5, 5)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, [], []);
        }

        var handle = CreateHandle();

        var allPawn = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Find, "Pawn"));
        Assert.That(allPawn.Ok, Is.True);
        Assert.That(allPawn.Total, Is.EqualTo(6));
        Assert.That(allPawn.Results[0], Does.Contain("class | Alpha.Pawn"));
        Assert.That(allPawn.Results.Skip(1).Take(4), Has.Some.Matches<string>(r => r.Contains("PawnTracker")));
        Assert.That(allPawn.Results.Skip(1).Take(4), Has.Some.Matches<string>(r => r.Contains("PawnHelper")));
        Assert.That(allPawn.Results[^1], Does.Contain("Beta.SubPawnManager"));

        var typesOnly = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Find, "Pawn", Kind: "type", NamespaceFilter: "Alpha"));
        Assert.That(typesOnly.Ok, Is.True);
        Assert.That(typesOnly.Total, Is.EqualTo(2));
        Assert.That(typesOnly.Results, Has.None.Matches<string>(r => r.Contains("Beta.SubPawnManager")));

        var fieldsOnly = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Find, "pawn", Kind: MemberKinds.Field));
        Assert.That(fieldsOnly.Ok, Is.True);
        Assert.That(fieldsOnly.Total, Is.EqualTo(1));
        Assert.That(fieldsOnly.Results[0], Does.Contain("field | Alpha.Pawn.int pawnId"));
    }

    [Test]
    public void Type_returns_compact_outline_with_base_interfaces_attributes_and_capped_members()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Pawn", "GameAsm", "Verse", "Pawn", "Verse.Pawn", TypeKinds.Class, "public", false, false, false, "T:Verse.ThingWithComps", "[]", null, 1, "Verse/Pawn.cs", 1, 100)
            };

            var typeIfaces = new[]
            {
                ("T:Verse.Pawn", "T:Verse.IExposable"),
                ("T:Verse.Pawn", "T:Verse.ISelectable")
            };

            var attrs = new[]
            {
                new AttributeRow("T:Verse.Pawn", "type", "T:Verse.StaticConstructorOnStartup", "[]")
            };

            var members = new[]
            {
                new MemberRow("F:Verse.Pawn.age", "T:Verse.Pawn", "GameAsm", MemberKinds.Field, "age", "int age", "T:System.Int32", "int", "public", false, false, false, false, 10, null, "Verse/Pawn.cs", 5, 5),
                new MemberRow("P:Verse.Pawn.Dead", "T:Verse.Pawn", "GameAsm", MemberKinds.Property, "Dead", "bool Dead", "T:System.Boolean", "bool", "public", false, false, false, false, 11, null, "Verse/Pawn.cs", 10, 10),
                new MemberRow("M:Verse.Pawn.#ctor", "T:Verse.Pawn", "GameAsm", MemberKinds.Constructor, ".ctor", "Pawn()", null, null, "public", false, false, false, false, 12, null, "Verse/Pawn.cs", 15, 18),
                new MemberRow("M:Verse.Pawn.Tick", "T:Verse.Pawn", "GameAsm", MemberKinds.Method, "Tick", "void Tick()", "T:System.Void", "void", "public", false, false, true, false, 13, null, "Verse/Pawn.cs", 20, 30),
                new MemberRow("M:Verse.Pawn.Kill", "T:Verse.Pawn", "GameAsm", MemberKinds.Method, "Kill", "void Kill()", "T:System.Void", "void", "public", false, true, false, false, 14, null, "Verse/Pawn.cs", 32, 45)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, typeIfaces, members, [], attrs);
        }

        var handle = CreateHandle();
        var result = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Type, "Verse.Pawn", Limit: 3));

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Outline, Is.Not.Null);
        Assert.That(result.Outline!.BaseType, Is.EqualTo("Verse.ThingWithComps"));
        Assert.That(result.Outline.Interfaces, Is.EqualTo(new[] { "Verse.IExposable", "Verse.ISelectable" }));
        Assert.That(result.Outline.Attributes, Is.EqualTo(new[] { "[StaticConstructorOnStartup]" }));
        Assert.That(result.Outline.TotalMembers, Is.EqualTo(5));
        Assert.That(result.Outline.LeftOut, Is.EqualTo(2));
        Assert.That(result.Outline.Members, Has.Count.EqualTo(3));
        Assert.That(result.Results, Is.EqualTo(result.Outline.Members));
        Assert.That(result.Hint, Does.Contain("omitted"));
        Assert.That(result.Outline.Members[0], Does.Contain("public field int age"));
        Assert.That(result.Outline.Members[1], Does.Contain("public property bool Dead"));
        Assert.That(result.Outline.Members[2], Does.Contain("public constructor Pawn()"));
    }

    [Test]
    public void Callers_and_callees_traverse_depth_preserve_via_compiler_generated_and_guard_cycles()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.A", "GameAsm", "Verse", "A", "Verse.A", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, "Verse/A.cs", 1, 50)
            };

            var members = new[]
            {
                new MemberRow("M:Verse.A.Start", "T:Verse.A", "GameAsm", MemberKinds.Method, "Start", "void Start()", "T:System.Void", "void", "public", false, false, false, false, 10, null, "Verse/A.cs", 5, 10),
                new MemberRow("M:Verse.A.Mid", "T:Verse.A", "GameAsm", MemberKinds.Method, "Mid", "void Mid()", "T:System.Void", "void", "public", false, false, false, false, 11, null, "Verse/A.cs", 12, 18),
                new MemberRow("M:Verse.A.Target", "T:Verse.A", "GameAsm", MemberKinds.Method, "Target", "void Target()", "T:System.Void", "void", "public", false, false, false, false, 12, null, "Verse/A.cs", 20, 28)
            };

            var edges = new[]
            {
                new EdgeRow("M:Verse.A.Start", "M:Verse.A.Mid", EdgeKinds.Call, "<Start>b__0"),
                new EdgeRow("M:Verse.A.Mid", "M:Verse.A.Target", EdgeKinds.CallVirt, null),
                new EdgeRow("M:Verse.A.Target", "M:Verse.A.Start", EdgeKinds.Delegate, null),
                new EdgeRow("M:Verse.A.Target", "M:System.Console.WriteLine(System.String)", EdgeKinds.Call, null)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, edges, []);
        }

        var handle = CreateHandle();

        var callers = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Callers, "Verse.A.Target", Depth: 3));
        Assert.That(callers.Ok, Is.True);
        Assert.That(callers.Results, Has.Some.Matches<string>(r => r.Contains("[d1] Verse.A.void Mid() (callvirt)")));
        Assert.That(callers.Results, Has.Some.Matches<string>(r => r.Contains("[d2] Verse.A.void Start() (call via <Start>b__0)")));

        var callees = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Callees, "Verse.A.Target", Depth: 2));
        Assert.That(callees.Ok, Is.True);
        Assert.That(callees.Results, Has.Some.Matches<string>(r => r.Contains("System.Console.WriteLine(System.String) (call) — external")));
        Assert.That(callees.Results, Has.Some.Matches<string>(r => r.Contains("[d1] Verse.A.void Start() (delegate)")));
        Assert.That(callees.Results, Has.Some.Matches<string>(r => r.Contains("[d2] Verse.A.void Mid() (call via <Start>b__0)")));
    }

    [Test]
    public void Refs_filters_field_reads_writes_and_type_refs_including_attributes()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.ThingDef", "GameAsm", "Verse", "ThingDef", "Verse.ThingDef", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, "Verse/ThingDef.cs", 1, 30),
                new TypeRow("T:Verse.MyAttr", "GameAsm", "Verse", "MyAttr", "Verse.MyAttr", TypeKinds.Class, "public", false, false, false, "T:System.Attribute", "[]", null, 2, "Verse/MyAttr.cs", 1, 10),
                new TypeRow("T:RimWorld.TradeUtility", "GameAsm", "RimWorld", "TradeUtility", "RimWorld.TradeUtility", TypeKinds.Class, "public", false, false, true, null, "[]", null, 3, "RimWorld/TradeUtility.cs", 1, 40)
            };

            var members = new[]
            {
                new MemberRow("F:Verse.ThingDef.tradeability", "T:Verse.ThingDef", "GameAsm", MemberKinds.Field, "tradeability", "int tradeability", "T:System.Int32", "int", "public", false, false, false, false, 10, null, "Verse/ThingDef.cs", 5, 5),
                new MemberRow("M:RimWorld.TradeUtility.CanTrade", "T:RimWorld.TradeUtility", "GameAsm", MemberKinds.Method, "CanTrade", "bool CanTrade()", "T:System.Boolean", "bool", "public", true, false, false, false, 11, null, "RimWorld/TradeUtility.cs", 10, 20),
                new MemberRow("M:RimWorld.TradeUtility.InitTrade", "T:RimWorld.TradeUtility", "GameAsm", MemberKinds.Method, "InitTrade", "void InitTrade()", "T:System.Void", "void", "public", true, false, false, false, 12, null, "RimWorld/TradeUtility.cs", 22, 30)
            };

            var edges = new[]
            {
                new EdgeRow("M:RimWorld.TradeUtility.CanTrade", "F:Verse.ThingDef.tradeability", EdgeKinds.FieldRead, null),
                new EdgeRow("M:RimWorld.TradeUtility.InitTrade", "F:Verse.ThingDef.tradeability", EdgeKinds.FieldWrite, null),
                new EdgeRow("M:RimWorld.TradeUtility.CanTrade", "T:Verse.MyAttr", EdgeKinds.TypeRef, null)
            };

            var attrs = new[]
            {
                new AttributeRow("T:RimWorld.TradeUtility", "type", "T:Verse.MyAttr", "[]")
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, edges, attrs);
        }

        var handle = CreateHandle();

        var reads = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Refs, "Verse.ThingDef.tradeability", Kind: "read"));
        Assert.That(reads.Ok, Is.True);
        Assert.That(reads.Results, Is.EqualTo(new[] { "field_read | RimWorld.TradeUtility.bool CanTrade() — RimWorld/TradeUtility.cs:10" }));

        var writes = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Refs, "Verse.ThingDef.tradeability", Kind: "write"));
        Assert.That(writes.Ok, Is.True);
        Assert.That(writes.Results, Is.EqualTo(new[] { "field_write | RimWorld.TradeUtility.void InitTrade() — RimWorld/TradeUtility.cs:22" }));

        var typeRefs = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Refs, "Verse.MyAttr", Kind: "type_ref"));
        Assert.That(typeRefs.Ok, Is.True);
        Assert.That(typeRefs.Total, Is.EqualTo(2));
        Assert.That(typeRefs.Results, Has.Some.Matches<string>(r => r.StartsWith("type_ref | RimWorld.TradeUtility.bool CanTrade()", StringComparison.Ordinal)));
        Assert.That(typeRefs.Results, Has.Some.Matches<string>(r => r.StartsWith("attribute | RimWorld.TradeUtility", StringComparison.Ordinal)));
    }

    [Test]
    public void Overrides_and_subtypes_traverse_inheritance_chains_and_interface_implementers_with_namespace_filter()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.IExposable", "GameAsm", "Verse", "IExposable", "Verse.IExposable", TypeKinds.Interface, "public", true, false, false, null, "[]", null, 1, null, null, null),
                new TypeRow("T:Verse.Thing", "GameAsm", "Verse", "Thing", "Verse.Thing", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 2, null, null, null),
                new TypeRow("T:RimWorld.Building", "GameAsm", "RimWorld", "Building", "RimWorld.Building", TypeKinds.Class, "public", false, false, false, "T:Verse.Thing", "[]", null, 3, null, null, null),
                new TypeRow("T:RimWorld.Turret", "GameAsm", "RimWorld", "Turret", "RimWorld.Turret", TypeKinds.Class, "public", false, false, false, "T:RimWorld.Building", "[]", null, 4, null, null, null)
            };

            var typeIfaces = new[]
            {
                ("T:Verse.Thing", "T:Verse.IExposable")
            };

            var members = new[]
            {
                new MemberRow("M:Verse.IExposable.ExposeData", "T:Verse.IExposable", "GameAsm", MemberKinds.Method, "ExposeData", "void ExposeData()", "T:System.Void", "void", "public", false, true, false, true, 10, null, null, null, null),
                new MemberRow("M:Verse.Thing.ExposeData", "T:Verse.Thing", "GameAsm", MemberKinds.Method, "ExposeData", "void ExposeData()", "T:System.Void", "void", "public", false, true, false, false, 11, null, null, null, null),
                new MemberRow("M:RimWorld.Building.ExposeData", "T:RimWorld.Building", "GameAsm", MemberKinds.Method, "ExposeData", "void ExposeData()", "T:System.Void", "void", "public", false, true, true, false, 12, null, null, null, null),
                new MemberRow("M:RimWorld.Turret.ExposeData", "T:RimWorld.Turret", "GameAsm", MemberKinds.Method, "ExposeData", "void ExposeData()", "T:System.Void", "void", "public", false, false, true, false, 13, null, null, null, null)
            };

            var edges = new[]
            {
                new EdgeRow("M:Verse.Thing.ExposeData", "M:Verse.IExposable.ExposeData", EdgeKinds.Implements, null),
                new EdgeRow("M:RimWorld.Building.ExposeData", "M:Verse.Thing.ExposeData", EdgeKinds.Override, null),
                new EdgeRow("M:RimWorld.Turret.ExposeData", "M:RimWorld.Building.ExposeData", EdgeKinds.Override, null)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, typeIfaces, members, edges, []);
        }

        var handle = CreateHandle();

        var subtypesAll = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Subtypes, "Verse.IExposable"));
        Assert.That(subtypesAll.Ok, Is.True);
        Assert.That(subtypesAll.Total, Is.EqualTo(3));
        Assert.That(subtypesAll.Results, Has.Some.Matches<string>(r => r.Contains("Verse.Thing")));
        Assert.That(subtypesAll.Results, Has.Some.Matches<string>(r => r.Contains("RimWorld.Building")));
        Assert.That(subtypesAll.Results, Has.Some.Matches<string>(r => r.Contains("RimWorld.Turret")));

        var subtypesFiltered = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Subtypes, "Verse.IExposable", NamespaceFilter: "RimWorld"));
        Assert.That(subtypesFiltered.Ok, Is.True);
        Assert.That(subtypesFiltered.Total, Is.EqualTo(2));
        Assert.That(subtypesFiltered.Results, Has.None.Matches<string>(r => r.Contains("Verse.Thing")));

        var overrides = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Overrides, "Verse.IExposable.ExposeData"));
        Assert.That(overrides.Ok, Is.True);
        Assert.That(overrides.Total, Is.EqualTo(3));
        Assert.That(overrides.Results, Has.Some.Matches<string>(r => r.StartsWith("implements | Verse.Thing.void ExposeData()", StringComparison.Ordinal)));
        Assert.That(overrides.Results, Has.Some.Matches<string>(r => r.StartsWith("override | RimWorld.Building.void ExposeData()", StringComparison.Ordinal)));
        Assert.That(overrides.Results, Has.Some.Matches<string>(r => r.StartsWith("override | RimWorld.Turret.void ExposeData()", StringComparison.Ordinal)));
    }

    [Test]
    public void Source_triggers_on_demand_decompile_returns_member_slice_and_blocks_whole_type_unless_requested()
    {
        var relPath = "Verse/Pawn.cs";
        var fullPath = Path.Combine(_sourceDir, relPath);

        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Pawn", "GameAsm", "Verse", "Pawn", "Verse.Pawn", TypeKinds.Class, "public", false, false, false, null, "[]", null, 1, null, null, null)
            };

            var members = new[]
            {
                new MemberRow("M:Verse.Pawn.Kill", "T:Verse.Pawn", "GameAsm", MemberKinds.Method, "Kill", "void Kill()", "T:System.Void", "void", "public", false, true, false, false, 10, null, null, null, null)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, [], []);
        }

        var decompileCount = 0;
        var handle = CreateHandle(typeId =>
        {
            decompileCount++;
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllLines(fullPath,
            [
                "namespace Verse",
                "{",
                "    public class Pawn",
                "    {",
                "        public virtual void Kill()",
                "        {",
                "            Destroy();",
                "        }",
                "    }",
                "}"
            ]);

            using var writeConn = SymbolGraphSchema.Open(_symbolsDbPath);
            SymbolGraphSchema.UpdateSourceLocations(
                writeConn,
                [("T:Verse.Pawn", relPath, 3, 9)],
                [("M:Verse.Pawn.Kill", relPath, 5, 8)],
                []);

            return relPath;
        });

        var blocked = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Source, "Verse.Pawn"));
        Assert.That(blocked.Ok, Is.False);
        Assert.That(blocked.Error, Does.Contain("whole_type=true"));
        Assert.That(decompileCount, Is.EqualTo(0));

        var memberSrc = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Source, "Verse.Pawn.Kill"));
        Assert.That(memberSrc.Ok, Is.True);
        Assert.That(decompileCount, Is.EqualTo(1));
        Assert.That(memberSrc.Source, Is.Not.Null);
        Assert.That(memberSrc.Source!.StartLine, Is.EqualTo(5));
        Assert.That(memberSrc.Source.EndLine, Is.EqualTo(8));
        Assert.That(memberSrc.Source.TotalLines, Is.EqualTo(4));
        Assert.That(memberSrc.Source.Code, Does.Contain("Destroy();"));
        Assert.That(memberSrc.Source.Code, Does.Not.Contain("namespace Verse"));

        var wholeType = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Source, "Verse.Pawn", WholeType: true));
        Assert.That(wholeType.Ok, Is.True);
        Assert.That(decompileCount, Is.EqualTo(1));
        Assert.That(wholeType.Source!.StartLine, Is.EqualTo(3));
        Assert.That(wholeType.Source.EndLine, Is.EqualTo(9));
    }

    [Test]
    public void Query_merges_mods_symbols_db_when_include_mods_is_true_and_reports_left_out_hints()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);
            var types = new[]
            {
                new TypeRow("T:Verse.ThingComp", "GameAsm", "Verse", "ThingComp", "Verse.ThingComp", TypeKinds.Class, "public", true, false, false, null, "[]", null, 1, null, null, null),
                new TypeRow("T:RimWorld.CompPower", "GameAsm", "RimWorld", "CompPower", "RimWorld.CompPower", TypeKinds.Class, "public", false, false, false, "T:Verse.ThingComp", "[]", null, 2, null, null, null)
            };
            SymbolGraphSchema.InsertBatch(conn, asm, types, [], [], [], []);
        }

        using (var modConn = SymbolGraphSchema.Open(_modsDbPath))
        {
            SymbolGraphSchema.Initialize(modConn);
            var now = DateTimeOffset.UtcNow;
            var modAsm = new AssemblyRow("MyMod", "1.0.0.0", "mvid-2", "sha-2", "/mods/MyMod.dll", "author.mymod", now);
            var modTypes = new[]
            {
                new TypeRow("T:MyMod.CompCustomA", "MyMod", "MyMod", "CompCustomA", "MyMod.CompCustomA", TypeKinds.Class, "public", false, false, false, "T:Verse.ThingComp", "[]", null, 1, null, null, null),
                new TypeRow("T:MyMod.CompCustomB", "MyMod", "MyMod", "CompCustomB", "MyMod.CompCustomB", TypeKinds.Class, "public", false, false, false, "T:Verse.ThingComp", "[]", null, 2, null, null, null)
            };
            SymbolGraphSchema.InsertBatch(modConn, modAsm, modTypes, [], [], [], []);
        }

        var handle = CreateHandle(withModsPath: true);

        var gameOnly = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Subtypes, "Verse.ThingComp", IncludeMods: false));
        Assert.That(gameOnly.Ok, Is.True);
        Assert.That(gameOnly.Total, Is.EqualTo(1));
        Assert.That(gameOnly.LeftOut, Is.EqualTo(0));

        var withModsCapped = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Subtypes, "Verse.ThingComp", Limit: 2, IncludeMods: true));
        Assert.That(withModsCapped.Ok, Is.True);
        Assert.That(withModsCapped.Total, Is.EqualTo(3));
        Assert.That(withModsCapped.Results, Has.Count.EqualTo(2));
        Assert.That(withModsCapped.LeftOut, Is.EqualTo(1));
        Assert.That(withModsCapped.Hint, Does.Contain("1 omitted"));
    }

    [Test]
    public void Callers_on_override_method_includes_polymorphic_callers_of_base_virtual_method()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Base", "GameAsm", "Verse", "Base", "Verse.Base", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 1, "Verse/Base.cs", 1, 30),
                new TypeRow("T:Verse.Sub", "GameAsm", "Verse", "Sub", "Verse.Sub", TypeKinds.Class, "public", false, false, false, "T:Verse.Base", "[]", null, 2, "Verse/Sub.cs", 1, 30),
                new TypeRow("T:Verse.Sibling", "GameAsm", "Verse", "Sibling", "Verse.Sibling", TypeKinds.Class, "public", false, false, false, "T:Verse.Base", "[]", null, 3, "Verse/Sibling.cs", 1, 30),
                new TypeRow("T:Verse.Caller", "GameAsm", "Verse", "Caller", "Verse.Caller", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 4, "Verse/Caller.cs", 1, 30)
            };

            var members = new[]
            {
                new MemberRow("M:Verse.Base.Kill", "T:Verse.Base", "GameAsm", MemberKinds.Method, "Kill", "void Kill()", "T:System.Void", "void", "public", false, true, false, false, 10, null, "Verse/Base.cs", 10, 15),
                new MemberRow("M:Verse.Sub.Kill", "T:Verse.Sub", "GameAsm", MemberKinds.Method, "Kill", "void Kill()", "T:System.Void", "void", "public", false, false, true, false, 11, null, "Verse/Sub.cs", 10, 15),
                new MemberRow("M:Verse.Sibling.Kill", "T:Verse.Sibling", "GameAsm", MemberKinds.Method, "Kill", "void Kill()", "T:System.Void", "void", "public", false, false, true, false, 12, null, "Verse/Sibling.cs", 10, 15),
                new MemberRow("M:Verse.Caller.DoWork", "T:Verse.Caller", "GameAsm", MemberKinds.Method, "DoWork", "void DoWork()", "T:System.Void", "void", "public", false, false, false, false, 13, null, "Verse/Caller.cs", 10, 15)
            };

            var edges = new[]
            {
                new EdgeRow("M:Verse.Sub.Kill", "M:Verse.Base.Kill", EdgeKinds.Override, null),
                new EdgeRow("M:Verse.Sibling.Kill", "M:Verse.Base.Kill", EdgeKinds.Override, null),
                new EdgeRow("M:Verse.Sibling.Kill", "M:Verse.Base.Kill", EdgeKinds.Call, null),
                new EdgeRow("M:Verse.Caller.DoWork", "M:Verse.Base.Kill", EdgeKinds.CallVirt, null)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, edges, []);
        }

        var handle = CreateHandle();
        var callers = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Callers, "Verse.Sub.Kill"));

        Assert.That(callers.Ok, Is.True);
        Assert.That(callers.Total, Is.EqualTo(1));
        Assert.That(callers.Results[0], Does.Contain("Verse.Caller.void DoWork() (callvirt via base)"));
        Assert.That(callers.Results, Has.None.Matches<string>(r => r.Contains("Verse.Sibling")));
        Assert.That(callers.Hint, Does.Contain("Includes polymorphic callers via overridden base method(s): Verse.Base.Kill."));
    }

    [Test]
    public void Type_outline_hides_redundant_property_accessors_while_keeping_standalone_methods()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-1", "sha-1", "/game/GameAsm.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Pawn", "GameAsm", "Verse", "Pawn", "Verse.Pawn", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 1, "Verse/Pawn.cs", 1, 50)
            };

            var members = new[]
            {
                new MemberRow("P:Verse.Pawn.IsPlayer", "T:Verse.Pawn", "GameAsm", MemberKinds.Property, "IsPlayer", "bool IsPlayer", "T:System.Boolean", "bool", "public", false, false, false, false, 10, null, "Verse/Pawn.cs", 5, 5),
                new MemberRow("M:Verse.Pawn.get_IsPlayer", "T:Verse.Pawn", "GameAsm", MemberKinds.Method, "get_IsPlayer", "bool get_IsPlayer()", "T:System.Boolean", "bool", "public", false, false, false, false, 11, null, "Verse/Pawn.cs", 5, 5),
                new MemberRow("M:Verse.Pawn.set_IsPlayer(System.Boolean)", "T:Verse.Pawn", "GameAsm", MemberKinds.Method, "set_IsPlayer", "void set_IsPlayer(bool value)", "T:System.Void", "void", "public", false, false, false, false, 12, null, "Verse/Pawn.cs", 5, 5),
                new MemberRow("M:Verse.Pawn.get_Custom", "T:Verse.Pawn", "GameAsm", MemberKinds.Method, "get_Custom", "int get_Custom()", "T:System.Int32", "int", "public", false, false, false, false, 13, null, "Verse/Pawn.cs", 10, 15)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], members, [], []);
        }

        var handle = CreateHandle();
        var result = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Type, "Verse.Pawn"));

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Outline, Is.Not.Null);
        Assert.That(result.Outline!.TotalMembers, Is.EqualTo(2));
        Assert.That(result.Outline.Members, Has.Some.Matches<string>(m => m.Contains("public property bool IsPlayer")));
        Assert.That(result.Outline.Members, Has.Some.Matches<string>(m => m.Contains("public method int get_Custom()")));
        Assert.That(result.Outline.Members, Has.None.Matches<string>(m => m.Contains("get_IsPlayer") || m.Contains("set_IsPlayer")));
    }

    [Test]
    public void Capped_list_queries_emit_compact_breakdown_and_strip_default_assembly_prefix()
    {
        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("Assembly-CSharp", "1.0.0.0", "mvid-1", "sha-1", "/game/Assembly-CSharp.dll", null, now);

            var types = new[]
            {
                new TypeRow("T:Verse.Foo", "Assembly-CSharp", "Verse", "Foo", "Verse.Foo", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 1, "Assembly-CSharp/Verse/Foo.cs", 10, 30),
                new TypeRow("T:RimWorld.FooData", "Assembly-CSharp", "RimWorld", "FooData", "RimWorld.FooData", TypeKinds.Struct, "public", false, true, false, "T:System.ValueType", "[]", null, 2, "Assembly-CSharp/RimWorld/FooData.cs", 5, 20),
                new TypeRow("T:RimWorld.FooHelper", "Assembly-CSharp", "RimWorld", "FooHelper", "RimWorld.FooHelper", TypeKinds.Class, "public", false, false, true, "T:System.Object", "[]", null, 3, "Assembly-CSharp/RimWorld/FooHelper.cs", 1, 25)
            };

            SymbolGraphSchema.InsertBatch(conn, asm, types, [], [], [], []);
        }

        var handle = CreateHandle();
        var result = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Find, "Foo", Limit: 1));

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Total, Is.EqualTo(3));
        Assert.That(result.LeftOut, Is.EqualTo(2));
        Assert.That(result.Results, Has.Count.EqualTo(1));
        Assert.That(result.Results[0], Does.Contain("Verse/Foo.cs:10"));
        Assert.That(result.Results[0], Does.Not.Contain("Assembly-CSharp/"));
        Assert.That(result.Breakdown, Is.Not.Null);
        Assert.That(result.Breakdown, Does.Contain("RimWorld: 2"));
        Assert.That(result.Breakdown, Does.Contain("Verse: 1"));
        Assert.That(result.Breakdown, Does.Contain("kinds: class: 2, struct: 1"));

        var uncapped = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Find, "Foo", Limit: 10));
        Assert.That(uncapped.Ok, Is.True);
        Assert.That(uncapped.LeftOut, Is.EqualTo(0));
        Assert.That(uncapped.Breakdown, Is.Null);
    }

    [Test]
    public void Chunked_sqlite_in_queries_handle_over_1000_ids_for_subtypes_edges_members_and_types()
    {
        const int directCount = 1100;
        const int grandChildCount = 30;

        using (var conn = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(conn);
            var now = DateTimeOffset.UtcNow;
            var asm = new AssemblyRow("GameAsm", "1.0.0.0", "mvid-big", "sha-big", "/game/GameAsm.dll", null, now);

            var types = new List<TypeRow>(directCount + grandChildCount + 10)
            {
                new("T:Big.Root", "GameAsm", "Big", "Root", "Big.Root", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 1, "Big/Root.cs", 1, 10),
                new("T:Big.IRoot", "GameAsm", "Big", "IRoot", "Big.IRoot", TypeKinds.Interface, "public", true, false, false, null, "[]", null, 2, "Big/IRoot.cs", 1, 5),
                new("T:Big.Target", "GameAsm", "Big", "Target", "Big.Target", TypeKinds.Class, "public", false, false, false, "T:System.Object", "[]", null, 3, "Big/Target.cs", 1, 20),
            };
            var typeIfaces = new List<(string TypeId, string InterfaceId)>
            {
                ("T:Big.Root", "T:Big.IRoot"),
            };
            var members = new List<MemberRow>(directCount + 10)
            {
                new("M:Big.Target.Ping", "T:Big.Target", "GameAsm", MemberKinds.Method, "Ping", "void Ping()", "T:System.Void", "void", "public", false, false, false, false, 10, null, "Big/Target.cs", 5, 10),
                new("F:Big.Target.Flag", "T:Big.Target", "GameAsm", MemberKinds.Field, "Flag", "int Flag", "T:System.Int32", "int", "public", false, false, false, false, 11, null, "Big/Target.cs", 3, 3),
            };
            var edges = new List<EdgeRow>(directCount * 2 + 10);

            var token = 100;
            for (var i = 0; i < directCount; i++)
            {
                var name = $"Child_{i:D4}";
                var typeId = $"T:Big.{name}";
                types.Add(new TypeRow(
                    typeId, "GameAsm", "Big", name, $"Big.{name}",
                    TypeKinds.Class, "public", false, false, false,
                    "T:Big.Root", "[]", null, token++, $"Big/{name}.cs", 1, 20));

                if (i % 250 == 0)
                    typeIfaces.Add((typeId, "T:Big.IRoot"));

                var callerId = $"M:Big.{name}.CallPing";
                members.Add(new MemberRow(
                    callerId, typeId, "GameAsm", MemberKinds.Method, "CallPing", "void CallPing()",
                    "T:System.Void", "void", "public", false, false, false, false,
                    token++, null, $"Big/{name}.cs", 5, 10));

                edges.Add(new EdgeRow(callerId, "M:Big.Target.Ping", EdgeKinds.Call, null));
                edges.Add(new EdgeRow(i < 600 ? callerId : typeId, "F:Big.Target.Flag", EdgeKinds.FieldRead, null));
            }

            // Spread grandchildren across chunk boundaries (0, 500, 1000, etc.) so hop-2 frontier > 1,000 IDs.
            for (var g = 0; g < grandChildCount; g++)
            {
                var parentIdx = (g * 37) % directCount;
                var name = $"GrandChild_{g:D4}";
                var typeId = $"T:Big.{name}";
                types.Add(new TypeRow(
                    typeId, "GameAsm", "Big", name, $"Big.{name}",
                    TypeKinds.Class, "public", false, false, false,
                    $"T:Big.Child_{parentIdx:D4}", "[]", null, token++, $"Big/{name}.cs", 1, 15));

                if (g < 3)
                {
                    var hop2CallerId = $"M:Big.{name}.OuterCall";
                    members.Add(new MemberRow(
                        hop2CallerId, typeId, "GameAsm", MemberKinds.Method, "OuterCall", "void OuterCall()",
                        "T:System.Void", "void", "public", false, false, false, false,
                        token++, null, $"Big/{name}.cs", 4, 8));
                    var hop1Idx = g * 500;
                    edges.Add(new EdgeRow(hop2CallerId, $"M:Big.Child_{hop1Idx:D4}.CallPing", EdgeKinds.Call, null));
                }
            }

            SymbolGraphSchema.InsertBatch(conn, asm, types, typeIfaces, members, edges, []);
        }

        var handle = CreateHandle();

        var subtypes = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Subtypes, "Big.Root", Limit: 20));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(subtypes.Ok, Is.True);
            Assert.That(subtypes.Total, Is.EqualTo(directCount + grandChildCount));
            Assert.That(subtypes.LeftOut, Is.EqualTo(directCount + grandChildCount - 20));
            Assert.That(subtypes.Results, Has.Count.EqualTo(20));
            Assert.That(subtypes.Results[0], Does.Contain("Big.Child_0000"));
            Assert.That(subtypes.Results[19], Does.Contain("Big.Child_0019"));
        }

        var callers = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Callers, "Big.Target.Ping", Depth: 2, Limit: 15));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(callers.Ok, Is.True);
            Assert.That(callers.Total, Is.EqualTo(directCount + 3));
            Assert.That(callers.LeftOut, Is.EqualTo(directCount + 3 - 15));
            Assert.That(callers.Results, Has.Count.EqualTo(15));
            Assert.That(callers.Results[0], Does.Contain("Big.Child_0000.void CallPing()"));
        }

        var refs = SymbolQueryService.Query(handle, new SourceQueryRequest(SourceQueryActions.Refs, "Big.Target.Flag", Limit: 10));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(refs.Ok, Is.True);
            Assert.That(refs.Total, Is.EqualTo(directCount));
            Assert.That(refs.LeftOut, Is.EqualTo(directCount - 10));
            Assert.That(refs.Results, Has.Count.EqualTo(10));
            Assert.That(refs.Results[0], Does.Contain("field_read | Big.Child_0000.void CallPing()"));
        }
    }
}
