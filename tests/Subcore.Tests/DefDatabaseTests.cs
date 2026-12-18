using System.Runtime.Versioning;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Game;
using Subcore.Core.Index;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class DefDatabaseTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-defdb-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void DefContentScanner_respects_loadfolders_version_and_conditional_dlc_folders()
    {
        var modWithLoadFolders = Path.Combine(_tempDir, "ModWithLoadFolders");
        WriteFile(modWithLoadFolders, "LoadFolders.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.6>
                <li>1.6</li>
              </v1.6>
              <v1.7>
                <li>Common</li>
                <li IfModActive="ludeon.rimworld.biotech">Compat/Biotech</li>
                <li IfModNotActive="ludeon.rimworld.royalty">Compat/NoRoyalty</li>
                <li IfModActiveAll="ludeon.rimworld.biotech,ludeon.rimworld.ideology">Compat/BioAndIdeo</li>
                <li IfModNotActiveAll="ludeon.rimworld.biotech,ludeon.rimworld.anomaly">Compat/NotBoth</li>
              </v1.7>
            </loadFolders>
            """);

        WriteFile(modWithLoadFolders, "1.4/Defs/Old14.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "1.5/Defs/Old15.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "1.6/Defs/Old16.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "Common/Defs/CommonItems.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "Compat/Biotech/Defs/BioItems.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "Compat/NoRoyalty/Defs/NoRoyaltyItems.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "Compat/BioAndIdeo/Defs/BioAndIdeoItems.xml", "<Defs />");
        WriteFile(modWithLoadFolders, "Compat/NotBoth/Defs/NotBothItems.xml", "<Defs />");

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "ludeon.rimworld.biotech"
        };

        var scanned = DefContentScanner.Scan(modWithLoadFolders, activeIds);
        var relDefs = scanned.DefFiles.Select(f => f.RelativePath).ToList();

        Assert.That(relDefs, Is.EquivalentTo(new[]
        {
            "Common/Defs/CommonItems.xml",
            "Compat/Biotech/Defs/BioItems.xml",
            "Compat/NoRoyalty/Defs/NoRoyaltyItems.xml",
            "Compat/NotBoth/Defs/NotBothItems.xml"
        }));

        var modWithoutLoadFolders = Path.Combine(_tempDir, "ModWithoutLoadFolders");
        WriteFile(modWithoutLoadFolders, "Defs/Root.xml", "<Defs />");
        WriteFile(modWithoutLoadFolders, "Common/Defs/Common.xml", "<Defs />");
        WriteFile(modWithoutLoadFolders, "1.7/Defs/V17.xml", "<Defs />");
        WriteFile(modWithoutLoadFolders, "1.6/Defs/Old16.xml", "<Defs />");

        var fallbackScanned = DefContentScanner.Scan(modWithoutLoadFolders, activeIds);
        var fallbackRelDefs = fallbackScanned.DefFiles.Select(f => f.RelativePath).ToList();

        Assert.That(fallbackRelDefs, Is.EquivalentTo(new[]
        {
            "Defs/Root.xml",
            "Common/Defs/Common.xml",
            "1.7/Defs/V17.xml"
        }));
    }

    [Test]
    public void DefLoader_parses_defs_with_exact_lines_patches_and_language_keys()
    {
        var modRoot = Path.Combine(_tempDir, "LoaderMod");
        WriteFile(modRoot, "Defs/Things.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef Name="BaseItem" Abstract="True">
                <category>Item</category>
              </ThingDef>
              <ThingDef ParentName="BaseItem" Class="CustomThingDef" MayRequire="ludeon.rimworld.biotech" MayRequireAnyOf="mod.a,mod.b">
                <defName>Test_Widget</defName>
                <label>test widget</label>
              </ThingDef>
            </Defs>
            """);

        WriteFile(modRoot, "Patches/Modify.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="Test_Widget"]/label</xpath>
                <value><label>patched widget</label></value>
              </Operation>
            </Patch>
            """);

        WriteFile(modRoot, "Languages/English/Keyed/Misc.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <Greeting>Hello RimWorld</Greeting>
            </LanguageData>
            """);

        WriteFile(modRoot, "Languages/English/DefInjected/ThingDef/Things.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <Test_Widget.label>Test Widget</Test_Widget.label>
            </LanguageData>
            """);

        var loaded = DefLoader.LoadMod(
            "test.loader",
            "Loader Mod",
            "project",
            modRoot,
            0,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "test.loader" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(loaded.Warnings, Is.Empty);
            Assert.That(loaded.Defs, Has.Count.EqualTo(2));

            var baseDef = loaded.Defs[0];
            Assert.That(baseDef.DefType, Is.EqualTo("ThingDef"));
            Assert.That(baseDef.XmlName, Is.EqualTo("BaseItem"));
            Assert.That(baseDef.DefName, Is.Null);
            Assert.That(baseDef.IsAbstract, Is.True);
            Assert.That(baseDef.StartLine, Is.EqualTo(3));
            Assert.That(baseDef.EndLine, Is.EqualTo(5));

            var concreteDef = loaded.Defs[1];
            Assert.That(concreteDef.DefType, Is.EqualTo("ThingDef"));
            Assert.That(concreteDef.DefName, Is.EqualTo("Test_Widget"));
            Assert.That(concreteDef.ParentName, Is.EqualTo("BaseItem"));
            Assert.That(concreteDef.IsAbstract, Is.False);
            Assert.That(concreteDef.ClassAttr, Is.EqualTo("CustomThingDef"));
            Assert.That(concreteDef.MayRequire, Is.EqualTo("ludeon.rimworld.biotech"));
            Assert.That(concreteDef.MayRequireAnyOf, Is.EqualTo("mod.a,mod.b"));
            Assert.That(concreteDef.Label, Is.EqualTo("test widget"));
            Assert.That(concreteDef.SourceFile, Is.EqualTo("Defs/Things.xml"));
            Assert.That(concreteDef.StartLine, Is.EqualTo(6));
            Assert.That(concreteDef.EndLine, Is.EqualTo(9));
            Assert.That(concreteDef.RawXml, Does.Contain("<defName>Test_Widget</defName>"));

            Assert.That(loaded.ParentRefs, Has.Count.EqualTo(1));
            Assert.That(loaded.ParentRefs[0].TargetDefName, Is.EqualTo("BaseItem"));
            Assert.That(loaded.ParentRefs[0].Kind, Is.EqualTo(DefRefKinds.Parent));

            Assert.That(loaded.Patches, Has.Count.EqualTo(1));
            Assert.That(loaded.Patches[0].SourceFile, Is.EqualTo("Patches/Modify.xml"));

            Assert.That(loaded.LanguageKeys, Has.Count.EqualTo(2));
            var keyed = loaded.LanguageKeys.Single(k => k.Kind == LanguageKeyKinds.Keyed);
            Assert.That(keyed.KeyName, Is.EqualTo("Greeting"));
            Assert.That(keyed.Value, Is.EqualTo("Hello RimWorld"));
            Assert.That(keyed.Line, Is.EqualTo(3));

            var defInjected = loaded.LanguageKeys.Single(k => k.Kind == LanguageKeyKinds.DefInjected);
            Assert.That(defInjected.DefType, Is.EqualTo("ThingDef"));
            Assert.That(defInjected.KeyName, Is.EqualTo("Test_Widget.label"));
            Assert.That(defInjected.Value, Is.EqualTo("Test Widget"));
        }
    }

    [Test]
    public void DefDatabaseManager_loads_core_dlc_and_fixture_xmlonly_with_defof_and_xml_refs()
    {
        using var game = new FakeGame();

        game.Write("game/Data/Core/Defs/CoreDefs.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef Name="ResourceBase" Abstract="True">
                <category>Item</category>
              </ThingDef>
              <ThingCategoryDef>
                <defName>Manufactured</defName>
                <label>manufactured</label>
              </ThingCategoryDef>
              <ThingDef ParentName="ResourceBase">
                <defName>WoodLog</defName>
                <label>wood</label>
              </ThingDef>
              <ThingDef ParentName="ResourceBase">
                <defName>Steel</defName>
                <label>steel</label>
                <costList>
                  <WoodLog>2</WoodLog>
                </costList>
              </ThingDef>
            </Defs>
            """);

        game.Write("game/Data/Biotech/About/About.xml", """
            <ModMetaData>
              <packageId>Ludeon.RimWorld.Biotech</packageId>
              <name>Biotech</name>
              <steamAppId>1826140</steamAppId>
            </ModMetaData>
            """);
        game.Write("game/Data/Biotech/Defs/BiotechDefs.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <defName>MechCore</defName>
                <label>mech core</label>
              </ThingDef>
            </Defs>
            """);

        var install = GameInstall.Read(game.Folder);
        var buildKey = BuildCache.BuildKey(install);
        var symbolsDbPath = BuildCache.ForBuild(game.Host, buildKey).SymbolsDb;

        using (var symConn = SymbolGraphSchema.Open(symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(symConn);
            var now = DateTimeOffset.UtcNow;
            SymbolGraphSchema.InsertBatch(
                symConn,
                new AssemblyRow("Assembly-CSharp", "1.7.0.0", "mvid", "sha", Path.Combine(game.Folder, "Assembly-CSharp.dll"), null, now),
                [
                    new TypeRow("T:RimWorld.ThingDefOf", "Assembly-CSharp", "RimWorld", "ThingDefOf", "RimWorld.ThingDefOf",
                        TypeKinds.Class, "public", false, false, true, "T:System.Object", "[]", null, 1, null, null, null)
                ],
                [],
                [
                    new MemberRow("F:RimWorld.ThingDefOf.Steel", "T:RimWorld.ThingDefOf", "Assembly-CSharp", MemberKinds.Field,
                        "Steel", "ThingDef Steel", "T:Verse.ThingDef", "Verse.ThingDef", "public", true, false, false, false, 2, null, null, null, null)
                ],
                [],
                [
                    new AttributeRow("T:RimWorld.ThingDefOf", "type", "T:RimWorld.DefOf", "[]")
                ]);
        }

        var fixturePath = Path.Combine(Repo.Fixtures, "XmlOnly");
        var manager = new DefDatabaseManager(game.Host, new SubcoreConfig { GameDir = game.Folder });
        var (handle, summary) = manager.BuildOrUpdate(
            buildKey: buildKey,
            includeMods: true,
            extraModPaths: [fixturePath]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(File.Exists(handle.GameDefsDbPath), Is.True);
            Assert.That(handle.ModsDefsDbPath, Is.Not.Null);
            Assert.That(File.Exists(handle.ModsDefsDbPath!), Is.True);

            Assert.That(summary.GameSources, Is.EqualTo(2));
            Assert.That(summary.GameDefs, Is.EqualTo(5));
            Assert.That(summary.ModSourcesIndexed, Is.EqualTo(1));
            Assert.That(summary.ModDefs, Is.EqualTo(1));
            Assert.That(summary.ModPatches, Is.EqualTo(1));
        }

        using (var gameConn = DefDatabaseSchema.Open(handle.GameDefsDbPath, readOnly: true))
        {
            using var woodRefCmd = gameConn.CreateCommand();
            woodRefCmd.CommandText = "SELECT COUNT(*) FROM def_refs WHERE target_def_name = 'WoodLog' AND kind = 'xml_ref';";
            Assert.That(Convert.ToInt32(woodRefCmd.ExecuteScalar()), Is.EqualTo(1));

            using var defOfCmd = gameConn.CreateCommand();
            defOfCmd.CommandText = "SELECT target_def_type, field_path FROM def_refs WHERE target_def_name = 'Steel' AND kind = 'def_of';";
            using var reader = defOfCmd.ExecuteReader();
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.GetString(0), Is.EqualTo("ThingDef"));
            Assert.That(reader.GetString(1), Is.EqualTo("RimWorld.ThingDefOf.Steel"));
        }

        using (var modsConn = DefDatabaseSchema.Open(handle.ModsDefsDbPath!, readOnly: true))
        {
            using var defCmd = modsConn.CreateCommand();
            defCmd.CommandText = "SELECT def_name, parent_name FROM defs WHERE mod_package_id = 'subcore.fixture.xmlonly';";
            using var defReader = defCmd.ExecuteReader();
            Assert.That(defReader.Read(), Is.True);
            Assert.That(defReader.GetString(0), Is.EqualTo("SubcoreFixture_Widget"));
            Assert.That(defReader.GetString(1), Is.EqualTo("ResourceBase"));

            using var refCmd = modsConn.CreateCommand();
            refCmd.CommandText = "SELECT COUNT(*) FROM def_refs WHERE target_def_name = 'Manufactured' AND kind = 'xml_ref';";
            Assert.That(Convert.ToInt32(refCmd.ExecuteScalar()), Is.EqualTo(1));
        }
    }

    [Test]
    public void DefDatabaseManager_updates_mods_incrementally_on_xml_change_and_removes_deleted_mods()
    {
        using var game = new FakeGame();

        var alphaDir = game.WriteMod("game/Mods/ModAlpha", "mod.alpha");
        game.Write("game/Mods/ModAlpha/Defs/Alpha.xml", """
            <Defs>
              <ThingDef><defName>Alpha_One</defName></ThingDef>
            </Defs>
            """);

        var betaDir = game.WriteMod("game/Mods/ModBeta", "mod.beta");
        game.Write("game/Mods/ModBeta/Defs/Beta.xml", """
            <Defs>
              <ThingDef><defName>Beta_One</defName></ThingDef>
            </Defs>
            """);

        var manager = new DefDatabaseManager(game.Host, new SubcoreConfig { GameDir = game.Folder });

        var (_, first) = manager.BuildOrUpdate(includeMods: true);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.ModSourcesIndexed, Is.EqualTo(2));
            Assert.That(first.ModSourcesSkipped, Is.EqualTo(0));
            Assert.That(first.ModSourcesRemoved, Is.EqualTo(0));
            Assert.That(first.ModDefs, Is.EqualTo(2));
        }

        var (_, second) = manager.BuildOrUpdate(includeMods: true);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(second.ModSourcesIndexed, Is.EqualTo(0));
            Assert.That(second.ModSourcesSkipped, Is.EqualTo(2));
            Assert.That(second.ModSourcesRemoved, Is.EqualTo(0));
        }

        File.WriteAllText(Path.Combine(alphaDir, "Defs", "Alpha.xml"), """
            <Defs>
              <ThingDef><defName>Alpha_One</defName></ThingDef>
              <ThingDef><defName>Alpha_Two</defName></ThingDef>
            </Defs>
            """);
        Directory.Delete(betaDir, recursive: true);

        var (handle, third) = manager.BuildOrUpdate(includeMods: true);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(third.ModSourcesIndexed, Is.EqualTo(1));
            Assert.That(third.ModSourcesSkipped, Is.EqualTo(0));
            Assert.That(third.ModSourcesRemoved, Is.EqualTo(1));
            Assert.That(third.ModDefs, Is.EqualTo(2));
        }

        using var modsConn = DefDatabaseSchema.Open(handle.ModsDefsDbPath!, readOnly: true);
        using var alphaCmd = modsConn.CreateCommand();
        alphaCmd.CommandText = "SELECT COUNT(*) FROM defs WHERE def_name = 'Alpha_Two';";
        Assert.That(Convert.ToInt32(alphaCmd.ExecuteScalar()), Is.EqualTo(1));

        using var betaCmd = modsConn.CreateCommand();
        betaCmd.CommandText = "SELECT COUNT(*) FROM sources WHERE mod_package_id = 'mod.beta';";
        Assert.That(Convert.ToInt32(betaCmd.ExecuteScalar()), Is.EqualTo(0));
    }

    [Test]
    public void EnsureReady_preserves_existing_historical_build_defs_db_without_clobbering()
    {
        var gameDir = Path.Combine(_tempDir, "Game");
        WriteFile(gameDir, "Version.txt", "1.7.5028");
        WriteFile(gameDir, "Assembly-CSharp.dll", "fake");
        WriteFile(gameDir, "Data/Core/About/About.xml", """
            <ModMetaData><packageId>ludeon.rimworld</packageId><name>Core</name></ModMetaData>
            """);
        WriteFile(gameDir, "Data/Core/Defs/New.xml", """
            <Defs><ThingDef><defName>CurrentGameDef</defName></ThingDef></Defs>
            """);

        var homeDir = Path.Combine(_tempDir, "home");
        var cacheDir = Path.Combine(_tempDir, "cache");
        var configDir = Path.Combine(_tempDir, "config");
        var host = new HostEnvironment(homeDir, name => name switch
        {
            "XDG_CONFIG_HOME" => configDir,
            "XDG_CACHE_HOME" => cacheDir,
            _ => null
        });
        var config = new SubcoreConfig { GameDir = gameDir };
        var manager = new DefDatabaseManager(host, config);

        const string oldBuildKey = "1.6.4000__unknown";
        var oldDbPath = DefCachePaths.GameDefsDbPath(host, oldBuildKey);
        using (var conn = DefDatabaseSchema.Open(oldDbPath))
        {
            DefDatabaseSchema.Initialize(conn);
            DefDatabaseSchema.SetMeta(conn, "build_key", oldBuildKey);
            var src = new DefSourceRow("ludeon.rimworld", "Core", "core", "/old/Core", 0, "old-hash", DateTimeOffset.UtcNow);
            var def = new RawDefRow(
                "ludeon.rimworld|Defs/Old.xml|1|ThingDef|OldGameDef",
                "ThingDef", "OldGameDef", null, null, false, null, null, null, null,
                "ludeon.rimworld", "Core", "Defs/Old.xml", "/old/Core/Defs/Old.xml", 1, 1,
                "<ThingDef><defName>OldGameDef</defName></ThingDef>");
            DefDatabaseSchema.InsertSourceBatch(conn, src, [def], [], [], []);
        }

        var oldHandle = manager.EnsureReady(oldBuildKey, includeMods: false);
        using var verifyConn = DefDatabaseSchema.Open(oldHandle.GameDefsDbPath, readOnly: true);
        var defs = DefDatabaseSchema.ReadRawDefs(verifyConn);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(defs, Has.Count.EqualTo(1));
            Assert.That(defs[0].DefName, Is.EqualTo("OldGameDef"));
        }

        Assert.Throws<Subcore.Core.SubcoreException>(() =>
            manager.EnsureReady("1.5.9999__missing", includeMods: false));
    }

    private static void WriteFile(string root, string relativePath, string content)
    {
        var full = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
