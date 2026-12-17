using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;
using Subcore.Mcp;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

public class GatewayConcurrencyTests
{
    private string _temp = null!;
    private HostEnvironment _host = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-gateway-test-").FullName;
        _host = CreateIsolatedHost();
    }

    [TearDown]
    public void TearDown()
    {
        if (!Directory.Exists(_temp))
            return;

        foreach (var entry in Directory.EnumerateFileSystemEntries(_temp, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(entry, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        File.SetAttributes(_temp, FileAttributes.Normal);
        Directory.Delete(_temp, recursive: true);
    }

    private HostEnvironment CreateIsolatedHost(Func<string, string?>? overrides = null, bool? isWindows = null)
    {
        var runDir = Path.Combine(_temp, "run");
        var configDir = Path.Combine(_temp, "config");
        var cacheDir = Path.Combine(_temp, "cache");
        var localAppData = Path.Combine(_temp, "AppData", "Local");
        var appData = Path.Combine(_temp, "AppData", "Roaming");
        return new HostEnvironment(_temp, name =>
            overrides?.Invoke(name) ?? name switch
            {
                "XDG_RUNTIME_DIR" => runDir,
                "XDG_CONFIG_HOME" => configDir,
                "XDG_CACHE_HOME" => cacheDir,
                "LOCALAPPDATA" => localAppData,
                "APPDATA" => appData,
                _ => null,
            })
        {
            IsWindows = isWindows ?? OperatingSystem.IsWindows(),
        };
    }

    [Test]
    public async Task BackgroundOperations_concurrent_start_poll_and_cancel_are_thread_safe()
    {
        var store = new RuntimeSessionStore(_host);
        var blocker = new ManualResetEventSlim(false);
        var provider = new BlockingIndexProvider(_temp, blocker);
        using var ops = new BackgroundOperations(_host, store, provider);

        var keys = Enumerable.Range(0, 12).Select(i => $"build-{i}").ToArray();
        var started = new ConcurrentBag<OperationRecord>();

        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() =>
        {
            var op = ops.StartIndex(keys[i % keys.Length], includeMods: false);
            started.Add(op);
        })));

        var distinctIds = started.Select(o => o.Id).Distinct(StringComparer.Ordinal).ToList();
        Assert.That(distinctIds, Has.Count.EqualTo(12));

        var cancelledIds = distinctIds.Take(4).ToHashSet(StringComparer.Ordinal);
        var completedIds = distinctIds.Skip(4).ToHashSet(StringComparer.Ordinal);

        var pollTasks = distinctIds.Select(id => ops.WaitForOperationAsync(id, waitSeconds: 5, CancellationToken.None)).ToArray();

        await Task.WhenAll(cancelledIds.Select(id => Task.Run(() =>
        {
            Assert.That(ops.CancelOperation(id), Is.True);
        })));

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
                var preStartEx = Assert.Throws<SubcoreException>(() => profile.LockOrThrow("Launch failed"));
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(preStartEx!.Message, Does.Contain("default"));
                    Assert.That(preStartEx.Message, Does.Contain("--profile"));
                    Assert.That(preStartEx.Message, Does.Contain("profile"));
                }

                gamePid = held.Start("/bin/sh", ["-c", "exec sleep 60"], _temp);
            }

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
            "XDG_CACHE_HOME" => game.Temp,
            "XDG_RUNTIME_DIR" => game.Temp,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(game.Temp, new ManualResetEventSlim(true)));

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

        var host = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDir,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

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
    public void FindConflictingDeployOp_normalizes_trailing_slashes_and_scopes_to_ModsDir()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDirA = Directory.CreateDirectory(Path.Combine(_temp, "mods-a")).FullName;
        var modsDirB = Directory.CreateDirectory(Path.Combine(_temp, "mods-b")).FullName;
        var wtARepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.scope.mod");
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.scope.mod");

        var hostA = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDirA,
            _ => null,
        });
        var hostB = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDirB,
            _ => null,
        });

        var store = new RuntimeSessionStore(hostA);
        using var opsA = new BackgroundOperations(hostA, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));
        using var opsB = new BackgroundOperations(hostB, new RuntimeSessionStore(hostB), new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_deploy_scope",
            Kind: "deploy",
            State: OperationStates.Deploying,
            Summary: "deploying test.scope.mod",
            Mod: "test.scope.mod",
            Profile: null,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: wtARepo + Path.DirectorySeparatorChar,
            ModsDir: modsDirA));

        Assert.DoesNotThrow(() => opsA.EnsureNoConflictingDeploy(ModRepo.Open(wtARepo), modsDirA));

        Assert.DoesNotThrow(() => opsB.EnsureNoConflictingDeploy(ModRepo.Open(wtBRepo), modsDirB));

        var ex = Assert.Throws<SubcoreException>(() => opsA.EnsureNoConflictingDeploy(ModRepo.Open(wtBRepo), modsDirA));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("test.scope.mod"));
            Assert.That(ex.Message, Does.Contain(modsDirA));
            Assert.That(ex.Message, Does.Contain("op_deploy_scope"));
        }
    }

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public void GameLauncher_Start_lock_contention_uses_FormatLockConflict()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        game.WriteMod("game/Mods/test.lock.mod", "test.lock.mod");
        var modDir = game.WriteMod("repo", "test.lock.mod");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(game.Host));
        var paths = new PathResolver(game.Host, config, new PathOverrides(GameDir: game.Folder, ModsDir: modsDir));
        var launcher = new GameLauncher(game.Host, config, paths, _ => { });
        var profile = TestProfile.Open(game.Host, TestProfile.DefaultName);
        var mod = ModRepo.Open(modDir);
        var gameInstall = GameInstall.Read(game.Folder);
        var order = new ResolvedOrder([], [], []);
        var run = new TestRun(mod.PackageId, []);
        var startMethod = typeof(GameLauncher).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic)!;

        using var held = profile.TryLock()!;
        var tie = Assert.Throws<TargetInvocationException>(() =>
            startMethod.Invoke(launcher, [profile, gameInstall, order, run, mod, new LaunchOptions(), CancellationToken.None, null]));
        var ex = tie!.InnerException as SubcoreException;
        Assert.That(ex, Is.Not.Null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("default"));
            Assert.That(ex.Message, Does.Contain("currently locked"));
            Assert.That(ex.Message, Does.Contain("serialize"));
            Assert.That(ex.Message, Does.Not.Contain("is in use. Try again."));
        }
    }

    [Test]
    public async Task DevTool_synchronous_deploy_detects_active_background_deploy_conflict()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        var wtARepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.sync.conflict.mod");
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.sync.conflict.mod");

        var host = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDir,
            "SUBCORE_PROJECTS_DIR" => _temp,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_deploy_sync",
            Kind: "deploy",
            State: OperationStates.Deploying,
            Summary: "deploying test.sync.conflict.mod",
            Mod: "test.sync.conflict.mod",
            Profile: null,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: wtARepo,
            ModsDir: modsDir));

        var tool = new DevTool(host, ops);
        var json = await tool.Dev(action: "deploy", mod: wtBRepo, launch: false, no_build: true, no_test: true);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            var error = root.GetProperty("error").GetString();
            Assert.That(error, Does.Contain("test.sync.conflict.mod"));
            Assert.That(error, Does.Contain(wtARepo));
            Assert.That(error, Does.Contain(wtBRepo));
            Assert.That(error, Does.Contain(modsDir));
            Assert.That(error, Does.Contain("op_deploy_sync"));
        }
    }

    [Test]
    public void ModInstaller_conflict_diagnostic_includes_conflicting_source_path()
    {
        var modsDir = Directory.CreateDirectory(Path.Combine(_temp, "Mods")).FullName;
        var otherRepo = ModRepo.Open(WriteMod(Path.Combine(_temp, "wt-other", "repo"), "other.mod"));
        var targetRepo = ModRepo.Open(WriteMod(Path.Combine(_temp, "wt-target", "repo"), "target.mod"));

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

    [Test]
    public void ReserveSyncDeploy_blocks_concurrent_sync_or_async_deploy_from_other_worktree_and_releases_on_Dispose()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        var wtARepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.reserve.mod");
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.reserve.mod");

        var host = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDir,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

        string leaseId;
        using (var lease = ops.ReserveSyncDeploy(ModRepo.Open(wtARepo), modsDir))
        {
            leaseId = lease.OperationId;
            var activeOp = store.GetOperation(leaseId);
            Assert.That(activeOp, Is.Not.Null);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(activeOp!.Kind, Is.EqualTo("deploy"));
                Assert.That(activeOp.State, Is.EqualTo(OperationStates.Deploying));
                Assert.That(activeOp.Mod, Is.EqualTo("test.reserve.mod"));
                Assert.That(activeOp.ModRoot, Is.EqualTo(wtARepo));
                Assert.That(activeOp.ModsDir, Is.EqualTo(modsDir));
            }

            var syncEx = Assert.Throws<SubcoreException>(() =>
                ops.ReserveSyncDeploy(ModRepo.Open(wtBRepo), modsDir));
            Assert.That(syncEx!.Message, Does.Contain(leaseId));
            Assert.That(syncEx.Message, Does.Contain("test.reserve.mod"));

            var asyncEx = Assert.Throws<SubcoreException>(() =>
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
            Assert.That(asyncEx!.Message, Does.Contain(leaseId));
            Assert.That(asyncEx.Message, Does.Contain("test.reserve.mod"));
        }

        var releasedOp = store.GetOperation(leaseId);
        Assert.That(releasedOp, Is.Not.Null);
        Assert.That(OperationStates.IsTerminal(releasedOp!.State), Is.True);

        string secondId;
        using (var lease2 = ops.ReserveSyncDeploy(ModRepo.Open(wtBRepo), modsDir))
        {
            secondId = lease2.OperationId;
            lease2.Complete(ok: true);
        }

        var completedOp = store.GetOperation(secondId);
        Assert.That(completedOp, Is.Not.Null);
        Assert.That(completedOp!.State, Is.EqualTo(OperationStates.Ready));
    }

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public void StartLaunch_restart_cancels_local_inflight_launch_and_rejects_foreign_process_launch()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        game.WriteMod("game/Mods/test.restart.mod", "test.restart.mod");
        var modDir = game.WriteMod("worktree-a/repo", "test.restart.mod");
        var modRepo = ModRepo.Open(modDir);

        var host = new HostEnvironment(game.Temp, name => name switch
        {
            "SUBCORE_GAME_DIR" => game.Folder,
            "SUBCORE_MODS_DIR" => modsDir,
            "XDG_CACHE_HOME" => game.Temp,
            "XDG_RUNTIME_DIR" => game.Temp,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(game.Temp, new ManualResetEventSlim(true)));

        using var foreignProc = Process.Start("/bin/sh", ["-c", "exec sleep 60"])!;
        try
        {
            var now = DateTimeOffset.UtcNow;
            store.UpsertOperation(new OperationRecord(
                Id: "op_foreign_launch",
                Kind: "launch",
                State: OperationStates.Loading,
                Summary: "loading",
                Mod: "test.restart.mod",
                Profile: TestProfile.DefaultName,
                OwnerPid: foreignProc.Id,
                GamePid: null,
                StartedAt: now,
                UpdatedAt: now,
                FinishedAt: null,
                Error: null,
                Hint: null,
                Result: null));

            var foreignEx = Assert.Throws<SubcoreException>(() =>
                ops.StartLaunch(modRepo, TestProfile.DefaultName, noMap: true, strict: false, restart: true, showWindow: false, timeoutSeconds: 10));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(foreignEx!.Message, Does.Contain("op_foreign_launch"));
                Assert.That(foreignEx.Message, Does.Contain(foreignProc.Id.ToString()));
            }
        }
        finally
        {
            foreignProc.Kill(entireProcessTree: true);
            foreignProc.WaitForExit();
        }

        game.Does("exec sleep 60");
        var op1 = ops.StartLaunch(modRepo, TestProfile.DefaultName, noMap: true, strict: false, restart: false, showWindow: false, timeoutSeconds: 15);
        try
        {
            Assert.That(OperationStates.IsTerminal(store.GetOperation(op1.Id)!.State), Is.False);

            var op2 = ops.StartLaunch(modRepo, TestProfile.DefaultName, noMap: true, strict: false, restart: true, showWindow: false, timeoutSeconds: 15);
            try
            {
                var op1After = store.GetOperation(op1.Id)!;
                var liveLaunches = store.Read().Operations
                    .Where(o => o.Kind is "launch" or "deploy_launch" && !OperationStates.IsTerminal(o.State))
                    .ToList();

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(op1After.State, Is.EqualTo(OperationStates.Failed));
                    Assert.That(op1After.Error, Does.Contain("cancelled"));
                    Assert.That(liveLaunches.Select(o => o.Id).ToList(), Is.EqualTo(new[] { op2.Id }));
                }
            }
            finally
            {
                ops.CancelOperation(op2.Id);
            }
        }
        finally
        {
            foreach (var profile in TestProfile.Running(host))
                GameStopper.Stop(profile);
        }
    }

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public void StartLaunch_restart_rejects_cancelling_active_deploy_launch_while_deploying()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        game.WriteMod("game/Mods/test.deployguard.mod", "test.deployguard.mod");
        var modDir = game.WriteMod("worktree-a/repo", "test.deployguard.mod");
        var modRepo = ModRepo.Open(modDir);

        var host = new HostEnvironment(game.Temp, name => name switch
        {
            "SUBCORE_GAME_DIR" => game.Folder,
            "SUBCORE_MODS_DIR" => modsDir,
            "XDG_CACHE_HOME" => game.Temp,
            "XDG_RUNTIME_DIR" => game.Temp,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(game.Temp, new ManualResetEventSlim(true)));

        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_deploy_launch_active",
            Kind: "deploy_launch",
            State: OperationStates.Deploying,
            Summary: "deploying test.deployguard.mod",
            Mod: "test.deployguard.mod",
            Profile: TestProfile.DefaultName,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: modDir,
            ModsDir: modsDir));

        var ex = Assert.Throws<SubcoreException>(() =>
            ops.StartLaunch(modRepo, TestProfile.DefaultName, noMap: true, strict: false, restart: true, showWindow: false, timeoutSeconds: 10));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("op_deploy_launch_active"));
            Assert.That(ex.Message, Does.Contain(OperationStates.Deploying));
            Assert.That(ex.Message, Does.Contain("test.deployguard.mod"));
            Assert.That(store.GetOperation("op_deploy_launch_active")?.State, Is.EqualTo(OperationStates.Deploying));
        }
    }

    [Test]
    [Platform("Linux")]
    public void FindConflictingDeployOp_canonicalizes_symlink_aliases_for_ModsDir_and_ModRoot()
    {
        var gameDir = Path.Combine(_temp, "game");
        var realModsDir = Directory.CreateDirectory(Path.Combine(_temp, "real-mods")).FullName;
        var symlinkModsDir = Path.Combine(_temp, "link-mods");
        Directory.CreateSymbolicLink(symlinkModsDir, realModsDir);

        var wtARealRepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.symlink.mod");
        var wtASymlinkRepo = Path.Combine(_temp, "wt-a-link");
        Directory.CreateSymbolicLink(wtASymlinkRepo, wtARealRepo);
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.symlink.mod");

        var host = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => realModsDir,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_deploy_symlink",
            Kind: "deploy",
            State: OperationStates.Deploying,
            Summary: "deploying test.symlink.mod",
            Mod: "test.symlink.mod",
            Profile: null,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: wtARealRepo,
            ModsDir: realModsDir));

        Assert.DoesNotThrow(() => ops.EnsureNoConflictingDeploy(ModRepo.Open(wtASymlinkRepo), symlinkModsDir));

        var ex = Assert.Throws<SubcoreException>(() => ops.EnsureNoConflictingDeploy(ModRepo.Open(wtBRepo), symlinkModsDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("op_deploy_symlink"));
            Assert.That(ex.Message, Does.Contain("test.symlink.mod"));
        }
    }

    [Test]
    public async Task DevTool_sync_fallback_enforces_deploy_reservation_and_live_launch_serialization()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        var wtARepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.syncfallback.mod");
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.syncfallback.mod");

        var host = new HostEnvironment(_temp, name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDir,
            "SUBCORE_PROJECTS_DIR" => _temp,
            "XDG_CACHE_HOME" => _temp,
            "XDG_RUNTIME_DIR" => _temp,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));
        var tool = new DevTool(host, ops);

        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_sync_deploy_conflict",
            Kind: "deploy",
            State: OperationStates.Deploying,
            Summary: "deploying test.syncfallback.mod",
            Mod: "test.syncfallback.mod",
            Profile: null,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: wtARepo,
            ModsDir: modsDir));

        var deployConflictJson = await tool.Dev(action: "sync", mod: wtBRepo, no_build: true, no_test: true);
        using (var doc = JsonDocument.Parse(deployConflictJson))
        {
            var root = doc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
                var error = root.GetProperty("error").GetString();
                Assert.That(error, Does.Contain("op_sync_deploy_conflict"));
                Assert.That(error, Does.Contain("test.syncfallback.mod"));
            }
        }

        store.Update(s => s.Operations.Clear());
        store.UpsertOperation(new OperationRecord(
            Id: "op_sync_live_launch",
            Kind: "launch",
            State: OperationStates.Loading,
            Summary: "loading test.syncfallback.mod",
            Mod: "test.syncfallback.mod",
            Profile: TestProfile.DefaultName,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null));

        var liveLaunchJson = await tool.Dev(action: "sync", mod: wtBRepo, no_build: true, no_test: true);
        using (var doc = JsonDocument.Parse(liveLaunchJson))
        {
            var root = doc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
                var error = root.GetProperty("error").GetString();
                Assert.That(error, Does.Contain("op_sync_live_launch"));
                Assert.That(error, Does.Contain("test.syncfallback.mod"));
            }
        }
    }

    [Test]
    [Platform("Linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void ReserveSyncDeploy_launch_records_deploy_launch_and_blocks_concurrent_launch_and_sync_fallback()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_temp, "projects-sync-launch")).FullName;
        var modARoot = WriteMod(Path.Combine(projectsDir, "mod-a"), "test.sync.a");
        var modBRoot = WriteMod(Path.Combine(projectsDir, "mod-b"), "test.sync.b");
        WriteMod(Path.Combine(modsDir, "test.sync.a"), "test.sync.a");
        WriteMod(Path.Combine(modsDir, "test.sync.b"), "test.sync.b");

        new SubcoreConfig
        {
            ProjectsDir = projectsDir,
            GameDir = game.Folder,
            ModsDir = modsDir,
        }.Save(SubcoreConfig.FilePath(_host));

        var store = new RuntimeSessionStore(_host);
        using var gate = new ManualResetEventSlim(true);
        using var ops = new BackgroundOperations(_host, store, new BlockingIndexProvider(_temp, gate));

        var modA = ModRepo.Open(modARoot);
        var modB = ModRepo.Open(modBRoot);

        using (var lease = ops.ReserveSyncDeploy(modA, modsDir, launch: true, profileName: TestProfile.DefaultName))
        {
            var activeOp = store.ActiveLaunchOperation();
            Assert.That(activeOp, Is.Not.Null);
            Assert.That(activeOp!.Kind, Is.EqualTo("deploy_launch"));
            Assert.That(activeOp.State, Is.EqualTo(OperationStates.Deploying));
            Assert.That(activeOp.Profile, Is.EqualTo(TestProfile.DefaultName));

            var exSync = Assert.Throws<SubcoreException>(() =>
                ops.ReserveSyncDeploy(modB, modsDir, launch: true, profileName: TestProfile.DefaultName));
            Assert.That(exSync!.Message, Does.Contain(activeOp.Id));

            var exLaunch = Assert.Throws<SubcoreException>(() =>
                ops.StartLaunch(modB, TestProfile.DefaultName, noMap: true, strict: false, restart: false, showWindow: false, timeoutSeconds: 5));
            Assert.That(exLaunch!.Message, Does.Contain(activeOp.Id));

            var exRestart = Assert.Throws<SubcoreException>(() =>
                ops.StartLaunch(modB, TestProfile.DefaultName, noMap: true, strict: false, restart: true, showWindow: false, timeoutSeconds: 5));
            Assert.That(exRestart!.Message, Does.Contain("building/deploying"));

            var exDeployLaunch = Assert.Throws<SubcoreException>(() =>
                ops.StartDeploy(modB, TestProfile.DefaultName, launch: true, noBuild: true, noTest: true, takeover: false, gameRefs: false, noMap: true, strict: false, showWindow: false, timeoutSeconds: 5));
            Assert.That(exDeployLaunch!.Message, Does.Contain(activeOp.Id));

            lease.Complete(ok: true);
        }

        Assert.That(store.ActiveLaunchOperation(), Is.Null);
        using var nextLease = ops.ReserveSyncDeploy(modB, modsDir, launch: true, profileName: TestProfile.DefaultName);
        Assert.That(store.ActiveLaunchOperation(), Is.Not.Null);
    }

    [Test]
    public void RuntimeSessionStore_isolates_session_files_inside_temp_root()
    {
        var store = new RuntimeSessionStore(_host);
        store.Update(_ => { });

        var winHost = CreateIsolatedHost(isWindows: true);
        var winStore = new RuntimeSessionStore(winHost);
        winStore.Update(_ => { });

        var globalRuntimePrefix = Path.Combine(Path.GetTempPath(), "subcore-runtime-");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ProjectsBoundary.IsInsideRoot(store.SessionPath, _temp), Is.True);
            Assert.That(ProjectsBoundary.IsInsideRoot(store.LockPath, _temp), Is.True);
            Assert.That(File.Exists(store.SessionPath), Is.True);
            Assert.That(store.SessionPath, Does.Not.StartWith(globalRuntimePrefix));

            Assert.That(ProjectsBoundary.IsInsideRoot(winStore.SessionPath, _temp), Is.True);
            Assert.That(ProjectsBoundary.IsInsideRoot(winStore.LockPath, _temp), Is.True);
            Assert.That(File.Exists(winStore.SessionPath), Is.True);
            Assert.That(winStore.SessionPath, Does.Contain(Path.Combine("AppData", "Local", "subcore", "run")));
        }
    }

    [Test]
    public void FindConflictingDeployOp_is_case_insensitive_when_host_is_windows()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        var wtARepo = WriteMod(Path.Combine(_temp, "wt-a", "repo"), "test.win.case.mod");
        var wtBRepo = WriteMod(Path.Combine(_temp, "wt-b", "repo"), "test.win.case.mod");

        var winHost = CreateIsolatedHost(
            name => name switch
            {
                "SUBCORE_GAME_DIR" => gameDir,
                "SUBCORE_MODS_DIR" => modsDir,
                _ => null,
            },
            isWindows: true);
        var store = new RuntimeSessionStore(winHost);
        using var ops = new BackgroundOperations(winHost, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));

        var now = DateTimeOffset.UtcNow;
        store.UpsertOperation(new OperationRecord(
            Id: "op_win_case_modroot",
            Kind: "deploy",
            State: OperationStates.Deploying,
            Summary: "deploying test.win.case.mod",
            Mod: "test.win.case.mod",
            Profile: null,
            OwnerPid: Environment.ProcessId,
            GamePid: null,
            StartedAt: now,
            UpdatedAt: now,
            FinishedAt: null,
            Error: null,
            Hint: null,
            Result: null,
            ModRoot: wtARepo.ToUpperInvariant(),
            ModsDir: modsDir));

        Assert.DoesNotThrow(() => ops.EnsureNoConflictingDeploy(ModRepo.Open(wtARepo), modsDir));

        store.Update(s =>
        {
            s.Operations.Clear();
            s.Operations.Add(new OperationRecord(
                Id: "op_win_case_modsdir",
                Kind: "deploy",
                State: OperationStates.Deploying,
                Summary: "deploying test.win.case.mod",
                Mod: "test.win.case.mod",
                Profile: null,
                OwnerPid: Environment.ProcessId,
                GamePid: null,
                StartedAt: now,
                UpdatedAt: now,
                FinishedAt: null,
                Error: null,
                Hint: null,
                Result: null,
                ModRoot: wtARepo,
                ModsDir: modsDir.ToUpperInvariant()));
        });

        var ex = Assert.Throws<SubcoreException>(() => ops.EnsureNoConflictingDeploy(ModRepo.Open(wtBRepo), modsDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("op_win_case_modsdir"));
            Assert.That(ex.Message, Does.Contain("test.win.case.mod"));
        }
    }

    [Test]
    public void BackgroundOperations_Dispose_drains_workers_and_disposes_shutdown_safely()
    {
        var store = new RuntimeSessionStore(_host);
        using var gate = new ManualResetEventSlim(false);
        var provider = new BlockingIndexProvider(_temp, gate);
        var ops = new BackgroundOperations(_host, store, provider);

        var op = ops.StartIndex("drain-test", includeMods: false);
        Assert.That(OperationStates.IsTerminal(store.GetOperation(op.Id)!.State), Is.False);

        // Dispose should cancel the worker, wait for it to drain, and dispose _shutdown cleanly.
        ops.Dispose();
        Assert.DoesNotThrow(() => ops.Dispose());

        var shutdownField = typeof(BackgroundOperations).GetField("_shutdown", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var shutdownCts = (CancellationTokenSource)shutdownField.GetValue(ops)!;
        Assert.That(() => _ = shutdownCts.Token, Throws.TypeOf<ObjectDisposedException>());

        var finalOp = store.GetOperation(op.Id);
        Assert.That(finalOp, Is.Not.Null);
        Assert.That(finalOp!.State, Is.EqualTo(OperationStates.Failed));
        Assert.That(finalOp.Error, Does.Contain("cancelled"));
    }

    [Test]
    public void BackgroundOperations_Dispose_bounds_drain_wait_for_stuck_worker_and_still_disposes_shutdown()
    {
        var store = new RuntimeSessionStore(_host);
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var provider = new UncancellableIndexProvider(_temp, started, release);
        var logger = new RecordingLogger<BackgroundOperations>();
        var ctor = typeof(BackgroundOperations).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(HostEnvironment), typeof(RuntimeSessionStore), typeof(ISourceIndexProvider), typeof(ILogger<BackgroundOperations>), typeof(TimeSpan)])!;
        var ops = (BackgroundOperations)ctor.Invoke([_host, store, provider, logger, TimeSpan.FromMilliseconds(150)]);

        try
        {
            _ = ops.StartIndex("stuck-worker", includeMods: false);
            Assert.That(started.Wait(TimeSpan.FromSeconds(5)), Is.True);

            var sw = Stopwatch.StartNew();
            ops.Dispose();
            sw.Stop();

            var shutdownField = typeof(BackgroundOperations).GetField("_shutdown", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var shutdownCts = (CancellationTokenSource)shutdownField.GetValue(ops)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
                Assert.That(() => _ = shutdownCts.Token, Throws.TypeOf<ObjectDisposedException>());
                Assert.That(logger.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase)), Is.True);
            }
        }
        finally
        {
            release.Set();
        }
    }

    [Test]
    public async Task BackgroundOperations_logs_catch_block_UpdateOp_failure_and_marks_operation_failed()
    {
        var store = new RuntimeSessionStore(_host);
        using var started = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var provider = new FailingIndexProvider(started, gate, new InvalidOperationException("simulated index boom"));
        var logger = new RecordingLogger<BackgroundOperations>();
        using var ops = new BackgroundOperations(_host, store, provider, logger);

        var op = ops.StartIndex("fail-update-test", includeMods: false);
        Assert.That(started.Wait(TimeSpan.FromSeconds(5)), Is.True);

        // Replace session.json with a directory so UpdateOp inside the worker's catch block throws.
        File.Delete(store.SessionPath);
        Directory.CreateDirectory(store.SessionPath);
        try
        {
            gate.Set();
            var finalOp = await ops.WaitForOperationAsync(op.Id, waitSeconds: 5, CancellationToken.None);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(finalOp, Is.Not.Null);
                Assert.That(finalOp!.State, Is.EqualTo(OperationStates.Failed));
                Assert.That(finalOp.Error, Does.Contain("simulated index boom"));
                Assert.That(logger.Entries.Any(e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException), Is.True);
                Assert.That(logger.Entries.Any(e => e.Level == LogLevel.Error && e.Message.Contains("Failed to persist failure record", StringComparison.Ordinal)), Is.True);
            }
        }
        finally
        {
            if (Directory.Exists(store.SessionPath))
                Directory.Delete(store.SessionPath, recursive: true);
        }
    }

    [Test]
    public async Task DevTool_cancelling_sync_deploy_propagates_cancellation_and_releases_lease()
    {
        var gameDir = Path.Combine(_temp, "game");
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        var modRepo = WriteMod(Path.Combine(_temp, "mod-cancel"), "test.cancel.mod");

        var host = CreateIsolatedHost(name => name switch
        {
            "SUBCORE_GAME_DIR" => gameDir,
            "SUBCORE_MODS_DIR" => modsDir,
            "SUBCORE_PROJECTS_DIR" => _temp,
            _ => null,
        });
        var store = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, store, new BlockingIndexProvider(_temp, new ManualResetEventSlim(true)));
        var tool = new DevTool(host, ops);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<TaskCanceledException>(async () =>
            await tool.Dev(action: "deploy", mod: modRepo, launch: false, no_build: true, no_test: true, cancellationToken: cts.Token));

        // The deploy lease must not be left stuck non-terminal after cancellation.
        Assert.That(store.Read().Operations.Where(o => !OperationStates.IsTerminal(o.State)), Is.Empty);
    }

    [Test]
    public void ToolRunner_cancellation_kills_running_child_process()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var runner = new ToolRunner(capture: true, cts.Token);
        var (fileName, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "ping -n 30 127.0.0.1 >nul" })
            : ("/bin/sh", new[] { "-c", "exec sleep 30" });

        var sw = Stopwatch.StartNew();
        Assert.Throws<OperationCanceledException>(() => runner.Run(fileName, args, _temp));
        sw.Stop();

        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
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

    private sealed class UncancellableIndexProvider(
        string root,
        ManualResetEventSlim started,
        ManualResetEventSlim release) : ISourceIndexProvider
    {
        public SourceIndexHandle EnsureReady(
            string? buildKey = null,
            bool includeMods = false,
            CancellationToken cancellationToken = default)
        {
            started.Set();
            release.Wait();
            var key = string.IsNullOrWhiteSpace(buildKey) ? "game" : buildKey;
            return new SourceIndexHandle(key, Path.Combine(root, $"{key}.db"), Path.Combine(root, key), null, null);
        }

        public bool IsBuildIndexed(string? buildKey = null) => false;
    }

    private sealed class FailingIndexProvider(
        ManualResetEventSlim started,
        ManualResetEventSlim gate,
        Exception failure) : ISourceIndexProvider
    {
        public SourceIndexHandle EnsureReady(
            string? buildKey = null,
            bool includeMods = false,
            CancellationToken cancellationToken = default)
        {
            started.Set();
            gate.Wait(cancellationToken);
            throw failure;
        }

        public bool IsBuildIndexed(string? buildKey = null) => false;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue((logLevel, formatter(state, exception), exception));
        }
    }
}
