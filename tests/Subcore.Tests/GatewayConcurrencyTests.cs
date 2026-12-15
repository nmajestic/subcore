using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Core.Mods;
using Subcore.Mcp;

namespace Subcore.Tests;

public class GatewayConcurrencyTests
{
    private string _temp = null!;
    private HostEnvironment _host = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-gateway-test-").FullName;
        _host = new HostEnvironment(_temp, _ => null);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_temp, recursive: true);

    [Test]
    public async Task BackgroundOperations_concurrent_start_poll_and_cancel_are_thread_safe()
    {
        var store = new RuntimeSessionStore(_host);
        var blocker = new ManualResetEventSlim(false);
        var provider = new BlockingIndexProvider(_temp, blocker);
        using var ops = new BackgroundOperations(_host, store, provider);

        // Start 12 distinct index operations concurrently plus duplicate requests for the same key.
        var keys = Enumerable.Range(0, 12).Select(i => $"build-{i}").ToArray();
        var started = new ConcurrentBag<OperationRecord>();

        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() =>
        {
            var op = ops.StartIndex(keys[i % keys.Length], includeMods: false);
            started.Add(op);
        })));

        var distinctIds = started.Select(o => o.Id).Distinct(StringComparer.Ordinal).ToList();
        Assert.That(distinctIds, Has.Count.EqualTo(12));

        // Cancel the first 4 operations concurrently while polling all 12.
        var cancelledIds = distinctIds.Take(4).ToHashSet(StringComparer.Ordinal);
        var completedIds = distinctIds.Skip(4).ToHashSet(StringComparer.Ordinal);

        var pollTasks = distinctIds.Select(id => ops.WaitForOperationAsync(id, waitSeconds: 5, CancellationToken.None)).ToArray();

        await Task.WhenAll(cancelledIds.Select(id => Task.Run(() =>
        {
            Assert.That(ops.CancelOperation(id), Is.True);
        })));

        // Release remaining operations.
        blocker.Set();

        var results = await Task.WhenAll(pollTasks);
        using (Assert.EnterMultipleScope())
        {
            foreach (var result in results)
            {
                Assert.That(result, Is.Not.Null);
                if (cancelledIds.Contains(result!.Id))
                {
                    Assert.That(result.State, Is.EqualTo(OperationStates.Failed));
                    Assert.That(result.Error, Does.Contain("cancelled"));
                }
                else
                {
                    Assert.That(completedIds.Contains(result.Id), Is.True);
                    Assert.That(result.State, Is.EqualTo(OperationStates.Ready));
                }
            }
        }

        // Subsequent StartIndex after Dispose must fail cleanly.
        ops.Dispose();
        Assert.That(() => ops.StartIndex("after-dispose", includeMods: false), Throws.TypeOf<ObjectDisposedException>());
    }

    [Test]
    [Platform("Linux")]
    public async Task RuntimeSessionStore_handles_concurrent_updates_and_profile_scoped_clear_isolation()
    {
        var profileA = TestProfile.Open(_host, "alpha");
        var profileB = TestProfile.Open(_host, "beta");

        int? gamePid = null;
        try
        {
            using (var heldA = profileA.TryLock()!)
            {
                gamePid = heldA.Start("/bin/sh", ["-c", "exec sleep 60"], _temp);
            }

            var primaryStore = new RuntimeSessionStore(_host);
            primaryStore.RecordGameStarted(profileA, pid: gamePid.Value, mod: "mod.alpha", modRoot: "/wt/alpha");

            // Concurrent wrong-profile / wrong-pid clears must not remove alpha's active game,
            // while concurrent operation upserts across multiple store instances must not lose data.
            var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            {
                var store = new RuntimeSessionStore(_host);
                store.ClearGame(profileB.Name);
                store.ClearGame(profileA.Name, onlyPid: gamePid.Value + 9999);

                var now = DateTimeOffset.UtcNow;
                var op = new OperationRecord(
                    Id: $"op_conc_{i:D2}",
                    Kind: "deploy",
                    State: OperationStates.Deploying,
                    Summary: $"deploying {i}",
                    Mod: $"mod.{i % 3}",
                    Profile: i % 2 == 0 ? profileA.Name : profileB.Name,
                    OwnerPid: Environment.ProcessId,
                    GamePid: null,
                    StartedAt: now,
                    UpdatedAt: now,
                    FinishedAt: null,
                    Error: null,
                    Hint: null,
                    Result: null,
                    ModRoot: $"/wt/{i}");
                store.UpsertOperation(op);
                _ = store.Read();
            }));

            await Task.WhenAll(tasks);

            var finalState = primaryStore.Read();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(finalState.ActiveGame, Is.Not.Null);
                Assert.That(finalState.ActiveGame!.Profile, Is.EqualTo("alpha"));
                Assert.That(finalState.ActiveGame.Pid, Is.EqualTo(gamePid.Value));
                Assert.That(finalState.Operations.Count(o => o.Id.StartsWith("op_conc_", StringComparison.Ordinal)), Is.EqualTo(20));
            }

            // Matching profile + pid clears cleanly.
            primaryStore.ClearGame(profileA.Name, onlyPid: gamePid.Value);
            Assert.That(primaryStore.Read().Operations.Count(o => o.Id.StartsWith("op_conc_", StringComparison.Ordinal)), Is.EqualTo(20));
        }
        finally
        {
            if (gamePid is { } pid)
            {
                using var kill = Process.Start("/bin/sh", ["-c", $"kill -s KILL -- -{pid}"]);
                kill.WaitForExit();
                Assert.That(() => profileA.InUse, Is.False.After(5000, 20));
            }
        }
    }

    [Test]
    [Platform("Linux")]
    public void ProfileLock_contention_diagnostics_name_profile_holder_and_resolution()
    {
        var profile = TestProfile.Open(_host, TestProfile.DefaultName);
        int? gamePid = null;
        try
        {
            using (var held = profile.TryLock()!)
            {
                // Before game process starts: diagnostic still names profile and distinct profile guidance.
                var preStartEx = Assert.Throws<SubcoreException>(() => profile.LockOrThrow("Launch failed"));
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(preStartEx!.Message, Does.Contain("default"));
                    Assert.That(preStartEx.Message, Does.Contain("--profile"));
                    Assert.That(preStartEx.Message, Does.Contain("profile"));
                }

                gamePid = held.Start("/bin/sh", ["-c", "exec sleep 60"], _temp);
            }

            // While running game holds the lock: diagnostic includes the holder PID.
            var runningEx = Assert.Throws<SubcoreException>(() => profile.LockOrThrow());
            using (Assert.EnterMultipleScope())
            {
                Assert.That(runningEx!.Message, Does.Contain("default"));
                Assert.That(runningEx.Message, Does.Contain($"pid {gamePid}"));
                Assert.That(runningEx.Message, Does.Contain("--profile"));
                Assert.That(runningEx.Message, Does.Contain("serialize"));
            }
        }
        finally
        {
            if (gamePid is { } pid)
            {
                using var kill = Process.Start("/bin/sh", ["-c", $"kill -s KILL -- -{pid}"]);
                kill.WaitForExit();
                Assert.That(() => profile.InUse, Is.False.After(5000, 20));
            }
        }
    }

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public void BackgroundOperations_StartLaunch_reports_actionable_diagnostics_on_external_profile_lock_and_live_launch()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        game.WriteMod("game/Mods/test.launch.mod", "test.launch.mod");
        var modDir = game.WriteMod("worktree-a/repo", "test.launch.mod");

        var host = new HostEnvironment(game.Temp, name => name switch
        {
            "SUBCORE_GAME_DIR" => game.Folder,
            "SUBCORE_MODS_DIR" => modsDir,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(game.Temp, new ManualResetEventSlim(true)));

        // Case 1: External ProfileLock held (without session.json ActiveGame).
        var profile = TestProfile.Open(host, TestProfile.DefaultName);
        using (var held = profile.TryLock()!)
        {
            var ex = Assert.Throws<SubcoreException>(() =>
                ops.StartLaunch(ModRepo.Open(modDir), TestProfile.DefaultName, noMap: true, strict: false, restart: false, showWindow: false, timeoutSeconds: 10));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(ex!.Message, Does.Contain("default"));
                Assert.That(ex.Message, Does.Contain("profile"));
                Assert.That(ex.Message, Does.Contain("serialize"));
            }
        }

        // Case 2: Live launch operation already in progress in session store.
        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_live_001",
            Kind: "launch",
            State: OperationStates.Loading,
            Summary: "loading",
            Mod: "test.launch.mod",
            Profile: TestProfile.DefaultName,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null));

        var liveEx = Assert.Throws<SubcoreException>(() =>
            ops.StartLaunch(ModRepo.Open(modDir), TestProfile.DefaultName, noMap: true, strict: false, restart: false, showWindow: false, timeoutSeconds: 10));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(liveEx!.Message, Does.Contain("op_live_001"));
            Assert.That(liveEx.Message, Does.Contain("default"));
            Assert.That(liveEx.Message, Does.Contain("profile"));
        }
    }

    [Test]
    public void Concurrent_worktree_deploy_to_same_ModsDir_and_packageId_surfaces_conflict_diagnostics()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        var wtARepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.conflict.mod");
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.conflict.mod");

        var host = new HostEnvironment(_temp, name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDir,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

        // Simulate worktree A actively deploying test.conflict.mod.
        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_deploy_wt_a",
            Kind: "deploy",
            State: OperationStates.Deploying,
            Summary: "deploying test.conflict.mod",
            Mod: "test.conflict.mod",
            Profile: null,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: wtARepo));

        var ex = Assert.Throws<SubcoreException>(() =>
            ops.StartDeploy(
                ModRepo.Open(wtBRepo),
                TestProfile.DefaultName,
                launch: false,
                noBuild: true,
                noTest: true,
                takeover: false,
                gameRefs: false,
                noMap: true,
                strict: false,
                showWindow: false,
                timeoutSeconds: 10));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("test.conflict.mod"));
            Assert.That(ex.Message, Does.Contain(wtARepo));
            Assert.That(ex.Message, Does.Contain(wtBRepo));
            Assert.That(ex.Message, Does.Contain(modsDir));
            Assert.That(ex.Message, Does.Contain("op_deploy_wt_a"));
        }
    }

    [Test]
    public void ModInstaller_conflict_diagnostic_includes_conflicting_source_path()
    {
        var modsDir = Directory.CreateDirectory(Path.Combine(_temp, "Mods")).FullName;
        var otherRepo = ModRepo.Open(WriteMod(Path.Combine(_temp, "wt-other", "repo"), "other.mod"));
        var targetRepo = ModRepo.Open(WriteMod(Path.Combine(_temp, "wt-target", "repo"), "target.mod"));

        // Deploy other.mod into the folder name that target.mod also uses.
        var collisionDir = Path.Combine(modsDir, targetRepo.FolderName);
        Directory.CreateDirectory(collisionDir);
        File.WriteAllText(
            Path.Combine(collisionDir, ".subcore-deploy.json"),
            $$"""{ "package_id": "other.mod", "source": "{{otherRepo.Root.Replace("\\", "\\\\")}}" }""");

        var ex = Assert.Throws<SubcoreException>(() =>
            ModInstaller.Install(targetRepo, PlayerFiles.List(targetRepo), modsDir, takeover: false));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("other.mod"));
            Assert.That(ex.Message, Does.Contain(otherRepo.Root));
            Assert.That(ex.Message, Does.Contain(targetRepo.Root));
            Assert.That(ex.Message, Does.Contain("--takeover"));
        }
    }

    private static string WriteMod(string root, string packageId)
    {
        var aboutDir = Directory.CreateDirectory(Path.Combine(root, "About")).FullName;
        File.WriteAllText(Path.Combine(aboutDir, "About.xml"), $"<ModMetaData><packageId>{packageId}</packageId></ModMetaData>");
        return root;
    }

    private sealed class BlockingIndexProvider(string root, ManualResetEventSlim gate) : ISourceIndexProvider
    {
        public SourceIndexHandle EnsureReady(
            string? buildKey = null,
            bool includeMods = false,
            CancellationToken cancellationToken = default)
        {
            gate.Wait(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var key = string.IsNullOrWhiteSpace(buildKey) ? "game" : buildKey;
            return new SourceIndexHandle(
                BuildKey: key,
                SymbolsDbPath: Path.Combine(root, $"{key}.db"),
                SourceDir: Path.Combine(root, key),
                ModsSymbolsDbPath: null,
                EnsureTypeDecompiled: null);
        }

        public bool IsBuildIndexed(string? buildKey = null) => false;
    }
}
