using System.Collections.Concurrent;
using NUnit.Framework;
using Subcore.Core.Mods;

namespace Subcore.Tests;

// Runs against a made-up mod in a temp folder. The "deploy" only records what it was asked to do.
public class ModWatcherTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly BlockingCollection<WatchBatch> _batches = [];
    private string _temp = null!;
    private string _mod = null!;
    private int _saves;
    private CancellationTokenSource _cancel = null!;
    private Task? _watch;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _mod = Path.Combine(_temp, "mod");
        _cancel = new CancellationTokenSource();
        _watch = null;
        while (_batches.TryTake(out _))
        {
        }

        Save("About/About.xml", "<ModMetaData><packageId>test.watched</packageId></ModMetaData>");
        Save("Defs/Items.xml");
        Save("Source/Mod/Mod.csproj");
        Save("Source/Mod/Mod.cs");
    }

    [TearDown]
    public void TearDown()
    {
        _cancel.Cancel();
        // Rethrows what went wrong in the watcher.
        Assert.That(_watch?.Wait(Timeout), Is.Not.False, "The watcher did not stop.");
        _cancel.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    [TestCase("Source/Mod/Mod.cs", true, false, ChangeKind.Rebuild)]
    [TestCase("Source/Mod/Embedded/names.txt", true, false, ChangeKind.Rebuild)]
    [TestCase("Directory.Build.props", false, false, ChangeKind.Rebuild)]
    [TestCase("subcore.json", false, false, ChangeKind.Rebuild)]
    [TestCase("Source/Mod/.Mod.cs.swp", true, false, ChangeKind.None)]
    [TestCase("Source/Mod/Output/Mod.dll", true, false, ChangeKind.None)]
    [TestCase("1.7/Assemblies/Mod.dll", false, true, ChangeKind.Redeploy)]
    [TestCase("Defs/Items.xml", false, true, ChangeKind.Redeploy)]
    [TestCase("LoadFolders.xml", false, false, ChangeKind.Redeploy)]
    [TestCase("README.md", false, false, ChangeKind.None)]
    public void Classifies_a_changed_file(string path, bool inProject, bool ships, ChangeKind expected)
    {
        Assert.That(ModChange.KindOf(path, inProject, ships), Is.EqualTo(expected));
    }

    [Test]
    public void A_burst_of_saves_is_one_batch()
    {
        // Longer than any pause a slow machine makes between two saves.
        Start(_ => true, quiet: TimeSpan.FromSeconds(1));

        Save("Defs/Items.xml");
        Save("Defs/New.xml");
        Save("README.md");
        Save("Source/Mod/Mod.cs");
        Save("Source/Mod/Mod.cs");
        AssertNext(rebuild: true, "Defs/Items.xml", "Defs/New.xml", "Source/Mod/Mod.cs");

        Save("Defs/Items.xml");
        AssertNext(rebuild: false, "Defs/Items.xml");
    }

    [Test]
    public void A_change_during_a_deploy_gives_one_more_run_after_it()
    {
        using var deploying = new SemaphoreSlim(0);
        using var finish = new SemaphoreSlim(0);
        var running = 0;
        Start(batch =>
        {
            Assert.That(Interlocked.Increment(ref running), Is.EqualTo(1), "Two deploys at once.");
            if (batch.Changes.Contains("Defs/Items.xml"))
            {
                deploying.Release();
                Assert.That(finish.Wait(Timeout));
            }

            Interlocked.Decrement(ref running);
            return true;
        });

        Save("Defs/Items.xml");
        Assert.That(deploying.Wait(Timeout));
        Save("Defs/New.xml");
        Save("Source/Mod/Mod.cs");
        finish.Release();
        AssertNext(rebuild: false, "Defs/Items.xml");
        AssertNext(rebuild: true, "Defs/New.xml", "Source/Mod/Mod.cs");
    }

    [Test]
    public void A_failed_build_is_retried_on_the_next_asset_change()
    {
        var works = false;
        Start(_ => Volatile.Read(ref works));

        Save("Defs/Items.xml");
        AssertNext(rebuild: true, "Defs/Items.xml");
        Volatile.Write(ref works, true);
        Save("Defs/Items.xml");
        AssertNext(rebuild: true, "Defs/Items.xml");
        Save("Defs/Items.xml");
        AssertNext(rebuild: false, "Defs/Items.xml");
    }

    [Test]
    public void Only_dlls_from_outside_the_deploy_start_one()
    {
        Start(batch =>
        {
            if (batch.Rebuild)
                Save("1.7/Assemblies/Mod.dll");
            return true;
        });

        // The DLL from the first build would show up here, or in a batch of its own before this one.
        Save("Source/Mod/Mod.cs");
        AssertNext(rebuild: true, "Source/Mod/Mod.cs");
        Save("Defs/Items.xml");
        AssertNext(rebuild: false, "Defs/Items.xml");

        Save("1.7/Assemblies/Mod.dll");
        AssertNext(rebuild: false, "1.7/Assemblies/Mod.dll");
    }

    [Test]
    public void Without_builds_a_dll_that_changes_during_a_deploy_starts_one_more()
    {
        Start(batch =>
        {
            if (batch.Changes.Contains("Source/Mod/Mod.cs"))
                Save("1.7/Assemblies/Mod.dll");
            return true;
        }, builds: false);

        Save("Source/Mod/Mod.cs");
        AssertNext(rebuild: true, "Source/Mod/Mod.cs");
        AssertNext(rebuild: false, "1.7/Assemblies/Mod.dll");
    }

    [Test]
    public void Sees_whole_folders_come_and_go()
    {
        Start(_ => true);

        // A new top-level folder, with a file that is already in it.
        Directory.CreateDirectory(Path.Combine(_temp, "Common/Patches"));
        File.WriteAllText(Path.Combine(_temp, "Common/Patches/A.xml"), "");
        Directory.Move(Path.Combine(_temp, "Common"), Path.Combine(_mod, "Common"));
        AssertNext(rebuild: false, "Common/Patches/A.xml");

        Save("Common/Patches/A.xml");
        AssertNext(rebuild: false, "Common/Patches/A.xml");

        Directory.Move(Path.Combine(_mod, "Common"), Path.Combine(_temp, "Common"));
        AssertNext(rebuild: false, "Common/Patches/A.xml");
    }

    private void Start(Func<WatchBatch, bool> deploy, TimeSpan? quiet = null, bool builds = true)
    {
        var watcher = new ModWatcher(
            _mod,
            batch =>
            {
                // Recorded last, so a test that has seen a batch knows that its deploy is over.
                var ok = deploy(batch);
                _batches.Add(batch);
                return ok;
            },
            quiet ?? TimeSpan.FromMilliseconds(50),
            builds);
        _watch = Task.Factory.StartNew(() => watcher.Run(_cancel.Token), TaskCreationOptions.LongRunning);
        AssertNext(rebuild: true);
    }

    private void AssertNext(bool rebuild, params string[] changes)
    {
        var deadline = DateTime.UtcNow + Timeout;
        WatchBatch? batch;
        while (!_batches.TryTake(out batch, TimeSpan.FromSeconds(1)))
        {
            if (_watch!.IsFaulted)
                _watch.Wait();
            Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "No deploy started.");
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(batch.Changes, Is.EqualTo(changes));
            Assert.That(batch.Rebuild, Is.EqualTo(rebuild));
        }
    }

    /// <summary>Saves like most editors: writes a file elsewhere and renames it over the original.</summary>
    private void Save(string path, string? content = null)
    {
        var target = Path.Combine(_mod, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var save = Interlocked.Increment(ref _saves);
        var temp = Path.Combine(_temp, $"save-{save}");
        File.WriteAllText(temp, content ?? new string('x', save));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, target, overwrite: true);
                break;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && attempt < 10)
            {
                Thread.Sleep(25);
            }
        }
    }
}
