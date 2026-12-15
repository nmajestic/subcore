using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Subcore.Tests;

#pragma warning disable MCP9005 // Testing MCP roots capability support.
[SupportedOSPlatform("linux")]
[Platform("Linux")]
public class McpGatewayResolutionTests
{
    private FakeGame _game = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;
    private string _nonModCwd = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _modsDir = Directory.CreateDirectory(Path.Combine(_game.Folder, "Mods")).FullName;
        _projectsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "projects")).FullName;
        _nonModCwd = Directory.CreateDirectory(Path.Combine(_game.Temp, "gateway-home")).FullName;
    }

    [TearDown]
    public void TearDown()
    {
        ClearReadOnlyAttributes(_game.Temp);
        _game.Dispose();
    }

    [Test]
    public async Task Explicit_mod_path_and_linked_git_worktree_work_for_mutating_mcp_operations_and_reject_out_of_root()
    {
        var modDir = WriteCompleteMod("projects/in-root-mod");
        Directory.CreateDirectory(Path.Combine(modDir, "docs"));
        await File.WriteAllTextAsync(
            Path.Combine(modDir, "docs", "index.md"),
            """
            ---
            title: Test Mod
            description: Test mod documentation.
            ---

            Overview.
            """);
        InitGitRepo(modDir);

        var worktreesParent = Directory.CreateDirectory(Path.Combine(_game.Temp, "worktrees")).FullName;
        var worktreeDir = Path.Combine(worktreesParent, "wt-feature");
        RunGit(modDir, "worktree", "add", "-b", "feature/mcp-wt", worktreeDir);

        var outOfRootMod = _game.WriteMod("outside/rogue-mod");

        await using var client = await ConnectAsync(_nonModCwd);

        var devCheck = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "check",
            ["mod"] = worktreeDir,
        });
        Assert.That(devCheck.GetProperty("ok").GetBoolean(), Is.True, devCheck.ToString());

        var agentsSync = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "agents_sync",
            ["mod"] = worktreeDir,
        });
        Assert.That(agentsSync.GetProperty("ok").GetBoolean(), Is.True, agentsSync.ToString());

        var docsSync = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "docs_sync",
            ["mod"] = worktreeDir,
        });
        Assert.That(docsSync.GetProperty("ok").GetBoolean(), Is.True, docsSync.ToString());

        var rejected = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "check",
            ["mod"] = outOfRootMod,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rejected.GetProperty("ok").GetBoolean(), Is.False, rejected.ToString());
            Assert.That(rejected.GetProperty("error").GetString(), Does.Contain("outside configured projects root"));
        }
    }

    [Test]
    public async Task Omitted_mod_when_cwd_is_a_valid_mod_repo_resolves_cleanly()
    {
        var modDir = WriteCompleteMod("projects/cwd-mod");
        var subDir = Directory.CreateDirectory(Path.Combine(modDir, "Defs")).FullName;

        await using var client = await ConnectAsync(subDir);

        var lint = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "lint",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lint.GetProperty("ok").GetBoolean(), Is.True, lint.ToString());
            Assert.That(
                Path.GetFullPath(lint.GetProperty("mod_root").GetString()!),
                Is.EqualTo(Path.GetFullPath(modDir)));
        }
    }

    [Test]
    public async Task Omitted_mod_when_cwd_is_non_mod_directory_returns_actionable_explicit_mod_error_across_tools()
    {
        var scenarioFile = Path.Combine(_nonModCwd, "test-scenario.yaml");
        await File.WriteAllTextAsync(scenarioFile, "name: gateway-test\n");

        await using var client = await ConnectAsync(_nonModCwd);

        var dev = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "build",
        });
        AssertActionableNonModError(dev, _nonModCwd);

        var verify = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "lint",
        });
        AssertActionableNonModError(verify, _nonModCwd);

        var defCheck = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
        {
            ["action"] = "check",
        });
        AssertActionableNonModError(defCheck, _nonModCwd);

        var harmony = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "patch_check",
        });
        AssertActionableNonModError(harmony, _nonModCwd);

        var project = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "adopt",
            ["dry_run"] = true,
        });
        AssertActionableNonModError(project, _nonModCwd);

        var scenarioOmitted = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "run",
            ["file"] = scenarioFile,
        });
        AssertActionableNonModError(scenarioOmitted, _nonModCwd);

        var scenarioDot = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "run",
            ["file"] = scenarioFile,
            ["mod"] = ".",
        });
        AssertActionableNonModError(scenarioDot, _nonModCwd);

        var reloadCSharp = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "reload_csharp",
        });
        AssertActionableNonModError(reloadCSharp, _nonModCwd);

        var diff = await CallJsonAsync(client, "subcore_diff", new Dictionary<string, object?>
        {
            ["action"] = "impact",
        });
        AssertActionableNonModError(diff, _nonModCwd);

        // LogTool's `mod` parameter is a packageId/name filter, not a mod path.
        var log = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
        {
            ["profile"] = "nonexistent",
        });
        Assert.That(log.GetProperty("ok").GetBoolean(), Is.False);
        Assert.That(log.GetProperty("error").GetString(), Does.Not.Contain("No RimWorld mod repository found"));
    }

    [Test]
    public async Task Mcp_roots_single_valid_mod_root_resolves_cleanly()
    {
        var modDir = WriteCompleteMod("projects/root-mod");
        var nonModRoot = Directory.CreateDirectory(Path.Combine(_game.Temp, "other-root")).FullName;

        await using var client = await ConnectAsync(
            _nonModCwd,
            rootsHandler: (_, _) => ValueTask.FromResult(new ListRootsResult
            {
                Roots =
                [
                    new Root { Uri = new Uri(nonModRoot).AbsoluteUri, Name = "workspace" },
                    new Root { Uri = new Uri(modDir).AbsoluteUri, Name = "mod" },
                ],
            }));

        var lint = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "lint",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lint.GetProperty("ok").GetBoolean(), Is.True, lint.ToString());
            Assert.That(
                Path.GetFullPath(lint.GetProperty("mod_root").GetString()!),
                Is.EqualTo(Path.GetFullPath(modDir)));
        }
    }

    [Test]
    public async Task Mcp_roots_decodes_file_uris_with_spaces_trailing_slashes_and_ignores_non_file_uris()
    {
        var modDir = WriteCompleteMod("projects/Mod With Spaces");
        var encodedUriWithTrailingSlash = new Uri(modDir).AbsoluteUri.TrimEnd('/') + "/";
        Assert.That(encodedUriWithTrailingSlash, Does.Contain("%20"));

        await using var client = await ConnectAsync(
            _nonModCwd,
            rootsHandler: (_, _) => ValueTask.FromResult(new ListRootsResult
            {
                Roots =
                [
                    new Root { Uri = "https://example.com/not-a-file", Name = "http" },
                    new Root { Uri = "ftp://files.example.com/mod", Name = "ftp" },
                    new Root { Uri = "not a valid uri", Name = "bad" },
                    new Root { Uri = encodedUriWithTrailingSlash, Name = "mod-with-spaces" },
                ],
            }));

        var lint = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "lint",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lint.GetProperty("ok").GetBoolean(), Is.True, lint.ToString());
            Assert.That(
                Path.GetFullPath(lint.GetProperty("mod_root").GetString()!),
                Is.EqualTo(Path.GetFullPath(modDir)));
        }
    }

    [Test]
    public async Task Mcp_roots_multiple_mod_roots_returns_clear_disambiguation_error()
    {
        var modA = _game.WriteMod("projects/mod-a");
        var modB = _game.WriteMod("projects/mod-b");

        await using var client = await ConnectAsync(
            _nonModCwd,
            rootsHandler: (_, _) => ValueTask.FromResult(new ListRootsResult
            {
                Roots =
                [
                    new Root { Uri = new Uri(modA).AbsoluteUri, Name = "mod-a" },
                    new Root { Uri = new Uri(modB).AbsoluteUri, Name = "mod-b" },
                ],
            }));

        var lint = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "lint",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lint.GetProperty("ok").GetBoolean(), Is.False, lint.ToString());
            var error = lint.GetProperty("error").GetString() ?? "";
            Assert.That(error, Does.Contain("Multiple RimWorld mod repositories"));
            Assert.That(error, Does.Contain(modA));
            Assert.That(error, Does.Contain(modB));
            Assert.That(error, Does.Contain("Pass the 'mod' parameter"));
        }
    }

    [Test]
    public async Task Mcp_roots_invalid_uris_and_throwing_handler_fall_back_to_explicit_mod_error()
    {
        await using (var invalidUriClient = await ConnectAsync(
            _nonModCwd,
            rootsHandler: (_, _) => ValueTask.FromResult(new ListRootsResult
            {
                Roots =
                [
                    new Root { Uri = "not a valid uri", Name = "bad" },
                    new Root { Uri = "https://example.com/not-a-file", Name = "http" },
                ],
            })))
        {
            var res = await CallJsonAsync(invalidUriClient, "subcore_verify", new Dictionary<string, object?>
            {
                ["action"] = "lint",
            });
            AssertActionableNonModError(res, _nonModCwd);
        }

        await using (var slowClient = await ConnectAsync(
            _nonModCwd,
            rootsHandler: async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
                return new ListRootsResult { Roots = [] };
            }))
        {
            var res = await CallJsonAsync(slowClient, "subcore_verify", new Dictionary<string, object?>
            {
                ["action"] = "lint",
            });
            AssertActionableNonModError(res, _nonModCwd);
        }
    }

    [Test]
    public async Task Scenario_run_with_omitted_mod_resolves_single_mcp_root()
    {
        var modDir = WriteCompleteMod("projects/scenario-root-mod");
        var scenarioFile = Path.Combine(_nonModCwd, "root-scenario.yaml");
        await File.WriteAllTextAsync(scenarioFile, "name: root-scenario\n");

        await using var client = await ConnectAsync(
            _nonModCwd,
            rootsHandler: (_, _) => ValueTask.FromResult(new ListRootsResult
            {
                Roots = [new Root { Uri = new Uri(modDir).AbsoluteUri, Name = "mod" }],
            }));

        var res = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "run",
            ["file"] = scenarioFile,
        });

        var error = res.TryGetProperty("error", out var errProp) ? errProp.GetString() ?? "" : "";
        using (Assert.EnterMultipleScope())
        {
            Assert.That(error, Does.Not.Contain("A ModRepo is required"));
            Assert.That(error, Does.Not.Contain("No RimWorld mod repository found"));
        }
    }

    [Test]
    public async Task Scenario_run_with_running_and_socket_resolves_relative_file_via_single_mcp_root()
    {
        var modDir = WriteCompleteMod("projects/scenario-running-root-mod");
        var scenarioDir = Directory.CreateDirectory(Path.Combine(modDir, "Scenarios")).FullName;
        var scenarioPath = Path.Combine(scenarioDir, "smoke.yaml");
        await File.WriteAllTextAsync(scenarioPath, "name: smoke-test\n");

        await using var client = await ConnectAsync(
            _nonModCwd,
            rootsHandler: (_, _) => ValueTask.FromResult(new ListRootsResult
            {
                Roots = [new Root { Uri = new Uri(modDir).AbsoluteUri, Name = "mod" }],
            }));

        var res = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "run",
            ["file"] = "Scenarios/smoke.yaml",
            ["running"] = true,
            ["socket"] = "/nonexistent/socket",
        });

        var error = res.TryGetProperty("error", out var errProp) ? errProp.GetString() ?? "" : "";
        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.GetProperty("ok").GetBoolean(), Is.False, res.ToString());
            Assert.That(error, Is.Not.Empty);
            Assert.That(error, Does.Not.Contain("Scenario file not found"));
            Assert.That(error, Does.Not.Contain("No RimWorld mod repository found"));
        }
    }

    [Test]
    public async Task Log_save_file_allows_linked_git_worktree_and_rejects_forged_out_of_root_worktree()
    {
        const string minimalSaveXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds><li>ludeon.rimworld</li></modIds>
                <modSteamIds><li>0</li></modSteamIds>
                <modNames><li>Core</li></modNames>
              </meta>
              <game />
            </savegame>
            """;

        var modDir = WriteCompleteMod("projects/in-root-save-mod");
        InitGitRepo(modDir);

        var worktreesParent = Directory.CreateDirectory(Path.Combine(_game.Temp, "save-worktrees")).FullName;
        var validWorktree = Path.Combine(worktreesParent, "wt-valid");
        RunGit(modDir, "worktree", "add", "-b", "feature/save-wt", validWorktree);

        var validSaveDir = Directory.CreateDirectory(Path.Combine(validWorktree, "fixtures")).FullName;
        var validSave = Path.Combine(validSaveDir, "test.rws");
        await File.WriteAllTextAsync(validSave, minimalSaveXml);

        var rogueMod = _game.WriteMod("outside/rogue-save-mod");
        InitGitRepo(rogueMod);
        var rogueWorktree = Path.Combine(worktreesParent, "wt-rogue");
        RunGit(rogueMod, "worktree", "add", "-b", "feature/rogue-wt", rogueWorktree);

        var rogueSaveDir = Directory.CreateDirectory(Path.Combine(rogueWorktree, "fixtures")).FullName;
        var rogueSave = Path.Combine(rogueSaveDir, "test.rws");
        await File.WriteAllTextAsync(rogueSave, minimalSaveXml);

        var forgedDir = Directory.CreateDirectory(Path.Combine(worktreesParent, "forged-wt")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(forgedDir, ".git"),
            $"gitdir: {Path.Combine(modDir, ".git", "worktrees", "nonexistent")}\n");
        var forgedSave = Path.Combine(forgedDir, "forged.rws");
        await File.WriteAllTextAsync(forgedSave, minimalSaveXml);

        await using var client = await ConnectAsync(_nonModCwd);

        var allowed = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
        {
            ["save_file"] = validSave,
        });
        Assert.That(allowed.GetProperty("ok").GetBoolean(), Is.True, allowed.ToString());

        var rejectedRogue = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
        {
            ["save_file"] = rogueSave,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rejectedRogue.GetProperty("ok").GetBoolean(), Is.False, rejectedRogue.ToString());
            Assert.That(rejectedRogue.GetProperty("error").GetString(), Does.Contain("outside allowed roots"));
        }

        var rejectedForged = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
        {
            ["save_file"] = forgedSave,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rejectedForged.GetProperty("ok").GetBoolean(), Is.False, rejectedForged.ToString());
            Assert.That(rejectedForged.GetProperty("error").GetString(), Does.Contain("outside allowed roots"));
        }
    }

    [Test]
    public async Task Scenario_validate_and_verify_patch_test_resolve_relative_files_against_mod_root_when_cwd_is_non_mod()
    {
        var modDir = WriteCompleteMod("projects/relative-files-mod");
        var scenarioDir = Directory.CreateDirectory(Path.Combine(modDir, "Scenarios")).FullName;
        var scenarioPath = Path.Combine(scenarioDir, "smoke.yaml");
        await File.WriteAllTextAsync(scenarioPath, "name: smoke-test\n");

        var defsDir = Directory.CreateDirectory(Path.Combine(modDir, "Defs")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(defsDir, "TestThings.xml"),
            """
            <Defs>
              <ThingDef>
                <defName>Test_Thing</defName>
                <label>test thing</label>
              </ThingDef>
            </Defs>
            """);

        var patchesDir = Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Patches")).FullName;
        var patchPath = Path.Combine(patchesDir, "Test.xml");
        await File.WriteAllTextAsync(
            patchPath,
            """
            <Patch>
              <Operation Class="PatchOperationAdd">
                <xpath>Defs/ThingDef[defName="Test_Thing"]</xpath>
                <value>
                  <description>Patched description.</description>
                </value>
              </Operation>
            </Patch>
            """);

        await using var client = await ConnectAsync(_nonModCwd);

        var scenario = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "validate",
            ["mod"] = modDir,
            ["file"] = "Scenarios/smoke.yaml",
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(scenario.GetProperty("ok").GetBoolean(), Is.True, scenario.ToString());
            Assert.That(
                Path.GetFullPath(scenario.GetProperty("source_path").GetString()!),
                Is.EqualTo(Path.GetFullPath(scenarioPath)));
        }

        var patchTest = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "patch_test",
            ["mod"] = modDir,
            ["patch_file"] = "1.7/Patches/Test.xml",
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(patchTest.GetProperty("ok").GetBoolean(), Is.True, patchTest.ToString());
            Assert.That(patchTest.GetProperty("files_tested").GetInt32(), Is.EqualTo(1));
            Assert.That(patchTest.GetProperty("succeeded").GetInt32(), Is.EqualTo(1));
            Assert.That(patchTest.GetProperty("failed").GetInt32(), Is.EqualTo(0));
            Assert.That(
                Path.GetFullPath(patchTest.GetProperty("files")[0].GetProperty("source_file").GetString()!),
                Is.EqualTo(Path.GetFullPath(patchPath)));
        }
    }

    [Test]
    public async Task Harmony_runtime_conflicts_with_dot_mod_in_non_mod_cwd_returns_actionable_explicit_mod_error()
    {
        await using var client = await ConnectAsync(_nonModCwd);

        var conflicts = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "conflicts",
            ["runtime"] = true,
            ["mod"] = ".",
        });

        AssertActionableNonModError(conflicts, _nonModCwd);
    }

    private string WriteCompleteMod(string relativePath)
    {
        var modDir = _game.WriteMod(relativePath);
        File.WriteAllText(
            Path.Combine(modDir, "About", "About.xml"),
            """
            <ModMetaData>
              <name>Test Mod</name>
              <author>Test Author</author>
              <packageId>test.mod</packageId>
              <description>Test mod for gateway resolution tests.</description>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);
        return modDir;
    }

    private static void AssertActionableNonModError(JsonElement root, string expectedCwd)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False, root.ToString());
            var error = root.GetProperty("error").GetString() ?? "";
            Assert.That(error, Does.Contain("No RimWorld mod repository found at the current working directory"));
            Assert.That(error, Does.Contain(expectedCwd));
            Assert.That(error, Does.Contain("Pass the 'mod' parameter"));
            Assert.That(error, Does.Not.Contain("'.' is not in a mod"));
        }
    }

    private static async Task<JsonElement> CallJsonAsync(
        McpClient client,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(toolName, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private Task<McpClient> ConnectAsync(
        string workingDirectory,
        Func<ListRootsRequestParams?, CancellationToken, ValueTask<ListRootsResult>>? rootsHandler = null)
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-gateway-test",
            Command = "dotnet",
            Arguments = [serverDll],
            WorkingDirectory = workingDirectory,
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = _game.Temp,
                ["XDG_CONFIG_HOME"] = Path.Combine(_game.Temp, "config"),
                ["XDG_CACHE_HOME"] = _game.Temp,
                ["XDG_RUNTIME_DIR"] = _game.Temp,
                ["SUBCORE_GAME_DIR"] = _game.Folder,
                ["SUBCORE_MODS_DIR"] = _modsDir,
                ["SUBCORE_PROJECTS_DIR"] = _projectsDir,
            },
        });

        var options = rootsHandler is null
            ? null
            : new McpClientOptions
            {
                Capabilities = new ClientCapabilities { Roots = new RootsCapability() },
                Handlers = new McpClientHandlers { RootsHandler = rootsHandler },
            };

        return McpClient.CreateAsync(transport, options);
    }

    private static void ClearReadOnlyAttributes(string rootDir)
    {
        if (!Directory.Exists(rootDir))
            return;

        foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            var attrs = File.GetAttributes(file);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    private static void InitGitRepo(string repoDir)
    {
        RunGit(repoDir, "init");
        RunGit(repoDir, "config", "user.email", "test@example.com");
        RunGit(repoDir, "config", "user.name", "Test User");
        RunGit(repoDir, "add", ".");
        RunGit(repoDir, "-c", "commit.gpgsign=false", "commit", "-m", "Initial commit");
    }

    private static void RunGit(string workingDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.That(proc.ExitCode, Is.EqualTo(0), $"git {string.Join(' ', args)} failed:\n{stdout}\n{stderr}");
    }
}
#pragma warning restore MCP9005
