using System.Reflection.PortableExecutable;
using System.Text.Json;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class SymbolGraphSchemaTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-index-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void Initialize_creates_all_tables_indexes_and_wal_mode()
    {
        var dbPath = Path.Combine(_tempDir, "nested", "symbols.db");

        using var conn = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(conn);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Scalar(conn, "PRAGMA journal_mode;"), Is.EqualTo("wal"));
            Assert.That(SymbolGraphSchema.GetMeta(conn, "schema_version"), Is.EqualTo("1"));

            var tables = QueryStrings(conn, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;");
            Assert.That(tables, Is.SupersetOf(new[]
            {
                "meta",
                "assemblies",
                "types",
                "type_interfaces",
                "members",
                "edges",
                "attributes",
                "sequence_points"
            }));

            var indexes = QueryStrings(conn, "SELECT name FROM sqlite_master WHERE type = 'index' AND name LIKE 'idx_%';");
            Assert.That(indexes, Is.EquivalentTo(new[]
            {
                "idx_types_name",
                "idx_types_full_name",
                "idx_types_namespace",
                "idx_types_base",
                "idx_types_assembly",
                "idx_type_interfaces_iface",
                "idx_members_type",
                "idx_members_name",
                "idx_members_assembly",
                "idx_edges_target_kind",
                "idx_edges_source_kind",
                "idx_attributes_target",
                "idx_attributes_type"
            }));
        }
    }

    [Test]
    public void InsertBatch_UpdateSourceLocations_and_DeleteAssemblyData_round_trip()
    {
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using var conn = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(conn);

        var now = DateTimeOffset.Parse("2026-12-14T12:00:00Z");
        var asm1 = new AssemblyRow("Assembly-CSharp", "1.7.9833.26819", "mvid-1", "sha-1", "/game/Assembly-CSharp.dll", null, now);
        var type1 = new TypeRow(
            "T:Verse.Pawn", "Assembly-CSharp", "Verse", "Pawn", "Verse.Pawn",
            TypeKinds.Class, "public", false, false, false, "T:Verse.ThingWithComps",
            "[]", null, 0x02000010, null, null, null);
        var member1 = new MemberRow(
            "M:Verse.Pawn.Kill(System.Nullable{Verse.DamageInfo},Verse.Hediff)",
            "T:Verse.Pawn", "Assembly-CSharp", MemberKinds.Method, "Kill",
            "void Kill(DamageInfo? dinfo, Hediff exactCulprit)",
            "T:System.Void", "void", "public", false, true, true, false,
            0x06000100, "deadbeef", null, null, null);
        var edge1 = new EdgeRow(member1.Id, "M:Verse.Thing.Destroy(Verse.DestroyMode)", EdgeKinds.Call, null);
        var attr1 = new AttributeRow(type1.Id, "type", "T:Verse.StaticConstructorOnStartup", "[]");

        SymbolGraphSchema.InsertBatch(
            conn,
            asm1,
            [type1],
            [(type1.Id, "T:Verse.ISelectable")],
            [member1],
            [edge1],
            [attr1]);

        var asm2 = new AssemblyRow("RimWorld", "1.7.5028.893", "mvid-2", "sha-2", "/game/RimWorld.dll", null, now);
        var type2 = new TypeRow(
            "T:RimWorld.Host", "RimWorld", "RimWorld", "Host", "RimWorld.Host",
            TypeKinds.Class, "public", false, true, true, null,
            "[]", null, 0x02000002, null, null, null);

        SymbolGraphSchema.InsertBatch(conn, asm2, [type2], [], [], [], []);

        SymbolGraphSchema.UpdateSourceLocations(
            conn,
            [(type1.Id, "Verse/Pawn.cs", 10, 500)],
            [(member1.Id, "Verse/Pawn.cs", 120, 185)],
            [
                new SequencePointRow(member1.Id, 0, 12, 122, 122, 9, 42),
                new SequencePointRow(member1.Id, 12, 24, 123, 123, 9, 30)
            ]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Scalar(conn, "SELECT source_file FROM types WHERE id = 'T:Verse.Pawn';"), Is.EqualTo("Verse/Pawn.cs"));
            Assert.That(Scalar(conn, $"SELECT start_line FROM members WHERE id = '{member1.Id}';"), Is.EqualTo(120L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM sequence_points;"), Is.EqualTo(2L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM type_interfaces;"), Is.EqualTo(1L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM edges;"), Is.EqualTo(1L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM attributes;"), Is.EqualTo(1L));
        }

        // Replace sequence points for member1 and verify old IL offsets are cleared.
        SymbolGraphSchema.UpdateSourceLocations(
            conn,
            [],
            [],
            [new SequencePointRow(member1.Id, 4, 16, 125, 125, 9, 25)]);
        Assert.That(Scalar(conn, "SELECT COUNT(*) FROM sequence_points;"), Is.EqualTo(1L));

        // Incremental re-index cleanup deletes Assembly-CSharp rows but leaves RimWorld intact.
        SymbolGraphSchema.DeleteAssemblyData(conn, "Assembly-CSharp");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM assemblies;"), Is.EqualTo(1L));
            Assert.That(Scalar(conn, "SELECT name FROM assemblies;"), Is.EqualTo("RimWorld"));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM types;"), Is.EqualTo(1L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM type_interfaces;"), Is.EqualTo(0L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM members;"), Is.EqualTo(0L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM edges;"), Is.EqualTo(0L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM attributes;"), Is.EqualTo(0L));
            Assert.That(Scalar(conn, "SELECT COUNT(*) FROM sequence_points;"), Is.EqualTo(0L));
        }
    }

    [Test]
    public void BuildCache_computes_sanitized_build_keys_and_cache_paths()
    {
        var host = new HostEnvironment(_tempDir, name => name == "XDG_CACHE_HOME" ? Path.Combine(_tempDir, "cache") : null)
        {
            IsWindows = false
        };

        var keyWithSteam = BuildCache.BuildKey("1.7.5028 rev893", "1.7.9833.26819", "27117547");
        var keyWithoutSteam = BuildCache.BuildKey("1.7.5028 rev893", "1.7.9833.26819", null);
        var missingDllInstall = new GameInstall(_tempDir, "1.7.5028 rev893", null, []);
        var paths = BuildCache.ForBuild(host, keyWithSteam);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(keyWithSteam, Is.EqualTo("1.7.5028_rev893__1.7.9833.26819__27117547"));
            Assert.That(keyWithoutSteam, Is.EqualTo("1.7.5028_rev893__1.7.9833.26819"));
            Assert.That(BuildCache.BuildKey(missingDllInstall), Is.EqualTo("1.7.5028_rev893__unknown"));
            Assert.That(BuildCache.SanitizeKeyPart("a/b:c*d?"), Is.EqualTo("a_b_c_d_"));
            Assert.That(paths.SymbolsDb, Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "builds", keyWithSteam, "symbols.db")));
            Assert.That(paths.SourceDir, Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "builds", keyWithSteam, "source")));
            Assert.That(paths.DefsSnapshotDir, Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "builds", keyWithSteam, "defs-snapshot")));
            Assert.That(paths.ManifestPath, Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "builds", keyWithSteam, "build.json")));
            Assert.That(paths.LockPath, Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "builds", keyWithSteam, "index.lock")));
            Assert.That(BuildCache.ModsSymbolsDbPath(host), Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "mods-symbols.db")));
            Assert.That(BuildCache.ModsLockPath(host), Is.EqualTo(Path.Combine(_tempDir, "cache", "subcore", "mods-index.lock")));
            Assert.That(BuildCache.TargetGameAssemblies[0], Is.EqualTo("Assembly-CSharp.dll"));
        }

        var manifest = new BuildManifest(
            keyWithSteam, "1.7.5028 rev893", "1.7.9833.26819", "27117547",
            "/game", DateTimeOffset.Parse("2026-12-14T12:00:00Z"),
            false, 1.25, null, 100, 500, 1200, ["Assembly-CSharp.dll"]);
        var json = JsonSerializer.Serialize(manifest);
        Assert.That(json, Does.Contain("\"build_key\""));
        Assert.That(json, Does.Contain("\"full_decompile_complete\""));
    }

    [Test]
    public void AssemblyRedirects_resolves_exact_wildcard_and_suppression_rules()
    {
        const string rimWorldRedirects =
            "UnityEngine*=UnityStubs;Unity.Newtonsoft.Json=;Unity.*=UnityStubs;Assembly-CSharp-firstpass=UnityStubs;0PrepatcherAPI=RimWorldWaylith.PrepatcherCompat";

        var redirects = AssemblyRedirects.Parse(rimWorldRedirects);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(redirects.TryRedirect("UnityEngine.CoreModule", out var coreTarget), Is.True);
            Assert.That(coreTarget, Is.EqualTo("UnityStubs"));

            Assert.That(redirects.TryRedirect("Unity.TextMeshPro", out var tmpTarget), Is.True);
            Assert.That(tmpTarget, Is.EqualTo("UnityStubs"));

            // Exact match suppresses even though Unity.* wildcard also matches.
            Assert.That(redirects.TryRedirect("Unity.Newtonsoft.Json", out var newtonTarget), Is.True);
            Assert.That(newtonTarget, Is.Null);

            Assert.That(redirects.TryRedirect("Assembly-CSharp-firstpass", out var firstpassTarget), Is.True);
            Assert.That(firstpassTarget, Is.EqualTo("UnityStubs"));

            Assert.That(redirects.TryRedirect("0PrepatcherAPI", out var prepatcherTarget), Is.True);
            Assert.That(prepatcherTarget, Is.EqualTo("RimWorldWaylith.PrepatcherCompat"));

            Assert.That(redirects.TryRedirect("0Harmony", out var harmonyTarget), Is.False);
            Assert.That(harmonyTarget, Is.EqualTo("0Harmony"));
            Assert.That(redirects.ResolveName("0Harmony"), Is.EqualTo("0Harmony"));
            Assert.That(redirects.ResolveName("Unity.Newtonsoft.Json"), Is.Null);
        }

        // Longest wildcard prefix wins.
        var precedence = AssemblyRedirects.Parse("Unity*=A;Unity.Core*=B");
        Assert.That(precedence.ResolveName("Unity.CoreModule"), Is.EqualTo("B"));
        Assert.That(precedence.ResolveName("Unity.Other"), Is.EqualTo("A"));

        // LoadFromGameDir reads RimWorld.runtimeconfig.json.
        var runtimeConfigPath = Path.Combine(_tempDir, "RimWorld.runtimeconfig.json");
        File.WriteAllText(runtimeConfigPath, $$"""
            {
              "runtimeOptions": {
                "configProperties": {
                  "WaylithClr.AssemblyNameRedirects": "{{rimWorldRedirects}}"
                }
              }
            }
            """);

        var loaded = AssemblyRedirects.LoadFromGameDir(_tempDir);
        Assert.That(loaded.ResolveName("UnityEngine.UI"), Is.EqualTo("UnityStubs"));
        Assert.That(AssemblyRedirects.LoadFromGameDir(Path.Combine(_tempDir, "missing")).ResolveName("UnityEngine.UI"), Is.EqualTo("UnityEngine.UI"));
    }

    [Test]
    public void SymbolId_formats_canonical_ids_and_short_type_names()
    {
        var assemblyPath = typeof(SymbolId).Assembly.Location;
        using var peFile = new PEFile(assemblyPath, PEStreamOptions.PrefetchEntireImage);
        var typeSystem = new DecompilerTypeSystem(peFile, new UniversalAssemblyResolver(assemblyPath, false, null));
        var symbolIdType = typeSystem.FindType(new FullTypeName(typeof(SymbolId).FullName!));
        var forEntityMethod = symbolIdType.GetMethods(m => m.Name == nameof(SymbolId.ForEntity)).Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(SymbolId.ForType(symbolIdType), Is.EqualTo("T:Subcore.Core.Index.SymbolId"));
            Assert.That(SymbolId.ForEntity(forEntityMethod), Is.EqualTo("M:Subcore.Core.Index.SymbolId.ForEntity(ICSharpCode.Decompiler.TypeSystem.IEntity)"));

            Assert.That(SymbolId.IsCanonicalId("T:Verse.Pawn"), Is.True);
            Assert.That(SymbolId.IsCanonicalId("M:Verse.Pawn.Kill"), Is.True);
            Assert.That(SymbolId.IsCanonicalId("F:Verse.ThingDef.tradeability"), Is.True);
            Assert.That(SymbolId.IsCanonicalId("P:Verse.Pawn.Dead"), Is.True);
            Assert.That(SymbolId.IsCanonicalId("E:Verse.Foo.OnBar"), Is.True);
            Assert.That(SymbolId.IsCanonicalId("Verse.Pawn"), Is.False);
            Assert.That(SymbolId.IsCanonicalId(null), Is.False);

            Assert.That(SymbolId.StripPrefix("M:Verse.Pawn.Kill"), Is.EqualTo("Verse.Pawn.Kill"));
            Assert.That(SymbolId.StripPrefix("Verse.Pawn"), Is.EqualTo("Verse.Pawn"));

            Assert.That(SymbolId.ShortTypeName("Verse.Pawn"), Is.EqualTo("Pawn"));
            Assert.That(SymbolId.ShortTypeName("System.Nullable{Verse.DamageInfo}"), Is.EqualTo("DamageInfo?"));
            Assert.That(SymbolId.ShortTypeName("System.Collections.Generic.Dictionary`2{System.String,Verse.Pawn}"), Is.EqualTo("Dictionary<String, Pawn>"));
            Assert.That(SymbolId.ShortTypeName("Verse.Thing[]"), Is.EqualTo("Thing[]"));
        }
    }

    private static object? Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static List<string> QueryStrings(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var results = new List<string>();
        while (reader.Read())
            results.Add(reader.GetString(0));
        return results;
    }
}
