using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Logs;

namespace Subcore.Tests;

// Runs in a made-up home folder, on logs written by hand.
public class RunLogTests
{
    private const string Xml = "subcore.fixture.xmlonly";
    private const string Harmony = "subcore.fixture.harmony";

    private static readonly string Sample = File.ReadAllText(Path.Combine(Repo.Root, "tests/Subcore.Tests/Samples/broken-run.txt"));

    private string _home = null!;
    private TestProfile _profile = null!;

    [SetUp]
    public void SetUp()
    {
        _home = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _profile = TestProfile.Open(new HostEnvironment(_home, _ => null));
        Directory.CreateDirectory(Path.GetDirectoryName(_profile.PlayerLog)!);
        SaveRun(_profile);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_home, recursive: true);

    [Test]
    public void A_run_is_cut_down_to_its_different_problems_by_mod()
    {
        File.WriteAllText(_profile.PlayerLog, Sample);
        // Harmony's own log is the only place for a refused patch when the mod catches the exception.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(_profile.PlayerLog)!, HarmonyLog.FileName), """
            ### Started from static System.Void Made.Up::.cctor()
            ### At 2030-01-02 10.00.02
            ### Exception from user "subcore.fixture.harmony", Harmony v3.0.0.0
            ### Original: System.Void Verse.Map::Tick()
            ### Patch class: HarmonyFixture.MapPatch
            ### System.ArgumentException: wrong __result
            ###    at HarmonyLib.PatchClassProcessor.Patch() in 0Harmony:token 0x1+0x1
            """);

        var summary = RunLog.Open(_profile).Read();

        Assert.That(summary.ToText(), Is.EqualTo("""
            subcore.fixture.harmony: 4 errors, 1 warning; other mods: 2 errors; mod unknown: 1 error. The game (started 2030-01-02 10:00) closed cleanly.

            subcore.fixture.harmony:
            [3] warning: The helper is slow
                logged by HarmonyFixture.Helper.Run lambda
            [4] 2x similar Exception ticking Ann (at (10, 0, 12)): System.NullReferenceException: Object reference not set to an instance of an object.
                at Verse.Thing.Destroy < HarmonyFixture.Trap.Spring (Trap.cs:12) < HarmonyFixture.Trap.Tick (Trap.cs:7)
            [5] Exception ticking Ann (at (10, 0, 12)): System.NullReferenceException: Object reference not set to an instance of an object.
                at HarmonyFixture.Trap.Tick (Trap.cs:9)
            [6] Root level exception in Update(): System.InvalidOperationException: outer ---> System.NullReferenceException: inner
                at Verse.Game.FinalizeInit, patched by postfix HarmonyFixture.GameFinalizeInitPatch.Postfix
            [8] Harmony refused the patch HarmonyFixture.MapPatch on System.Void Verse.Map::Tick(): System.ArgumentException: wrong __result

            subcore.fixture.xmlonly:
            [1] Could not load Texture2D at 'Made/Up1' for def 'SubcoreFixture_Widget' in any active mod or in base resources.
            [2] Could not load Texture2D at 'Made/Up2' for def 'SubcoreFixture_Widget' in any active mod or in base resources.

            Mod unknown:
            [7] Something else broke
                logged by Verse.Map.FinalizeInit
            """));
        Assert.That(summary.Failed);
        Assert.That(summary.Find(4).ToFullText(), Does.Contain("Verse.TickManager.DoSingleTick()").And.Contain("Exception ticking Old Bob"));
    }

    [Test]
    public void A_long_list_is_cut_to_one_screen_and_names_what_is_missing()
    {
        File.WriteAllText(_profile.PlayerLog, Sample.Replace("2030-01-02 10:00:07.000  INFO Log closed.", string.Concat(
            Enumerable.Range(0, 200).Select(i => $"2030-01-02 10:00:06.500 ERROR [Verse] Config error in SubcoreFixture_Widget: bad part Part{i}\n"))));

        var text = RunLog.Open(_profile).Read().ToText();

        Assert.That(text.Split('\n'), Has.Length.LessThan(65));
        Assert.That(text, Does.Contain("HarmonyFixture.Trap.Tick").And.Contain($" from {Xml}"));
    }

    [Test]
    public void Following_shows_each_problem_once_with_its_final_number()
    {
        var game = _profile.TryLock()!;
        var log = RunLog.Open(_profile);
        var seen = new List<(int, string)>();
        var half = Sample.IndexOf("Exception ticking Old Bob", StringComparison.Ordinal);

        Assert.That(log.Read().State, Is.EqualTo(RunState.Starting));
        File.WriteAllText(_profile.PlayerLog, Sample[..half]);
        foreach (var item in log.Follow(CancellationToken.None))
        {
            if (item.IsProblem)
                seen.Add((item.Number, item.Message));
            if (item.Number != 3)
                continue;
            // The game writes the rest and ends.
            File.AppendAllText(_profile.PlayerLog, Sample[half..]);
            game.Dispose();
        }

        Assert.That(log.Read().State, Is.EqualTo(RunState.ClosedCleanly));
        Assert.That(seen, Is.EqualTo(RunLog.Open(_profile).Read().Items.Where(item => item.IsProblem).Select(item => (item.Number, item.Message))));
    }

    [Test]
    public void Only_problems_of_the_mod_under_test_fail_the_run()
    {
        File.WriteAllText(_profile.PlayerLog, Sample);
        SaveRun(_profile, mod: Xml);
        Assert.That(RunLog.Open(_profile).Read().Failed);

        SaveRun(_profile, mod: "ludeon.rimworld");
        Assert.That(RunLog.Open(_profile).Read().Failed, Is.False);

        File.AppendAllText(_profile.PlayerLog,
            "2030-01-02 10:00:08.000  WARN [Verse] Caught exception while loading play data but there are active mods other than Core. Resetting mods config and trying again.\n");
        Assert.That(RunLog.Open(_profile).Read().Failed, "the game dropped every mod");
    }

    [Test]
    public void The_newest_run_is_used_and_without_one_the_error_says_what_to_do()
    {
        var host = new HostEnvironment(_home, _ => null);
        var headless = TestProfile.Open(host, "other", headless: true);
        Assert.That(() => RunLog.OpenNewest(host, "other"), Throws.TypeOf<SubcoreException>().With.Message.Contain("subcore launch"));

        SaveRun(headless, mod: Xml);
        File.SetLastWriteTimeUtc(TestRun.FilePath(_profile), new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.CreateDirectory(Path.GetDirectoryName(headless.PlayerLog)!);
        File.WriteAllText(headless.PlayerLog, Sample);

        Assert.That(RunLog.OpenNewest(host).Read().Run.Mod, Is.EqualTo(Xml));
        Assert.That(RunLog.OpenNewest(host, "other").Read().Run.Mod, Is.EqualTo(Xml));
    }

    private static void SaveRun(TestProfile profile, string mod = Harmony)
    {
        new TestRun(mod,
        [
            new LogMod(Xml, "Subcore Fixture: XML Only", Path.Combine(Repo.Fixtures, "XmlOnly")),
            new LogMod(Harmony, "Subcore Fixture: Harmony", Path.Combine(Repo.Fixtures, "Harmony")),
        ]).Save(profile);
        // A log older than its run is ignored, so the run has to be older than the sample's date.
        File.SetLastWriteTimeUtc(TestRun.FilePath(profile), new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }
}
