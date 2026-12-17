using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class LinkAndV09McpTests
{
    private FakeGame _game = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;
    private string _socketPath = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _modsDir = Directory.CreateDirectory(Path.Combine(_game.Folder, "Mods")).FullName;
        _projectsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "projects")).FullName;
        _socketPath = Path.Combine(_game.Temp, "link.sock");
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [Test]
    public async Task Link_read_and_act_round_trip_via_socket()
    {
        using var transport = CreateMockTransport(_socketPath);
        transport.Start();

        await using var client = await ConnectAsync();

        var ping = await CallJsonAsync(client, "subcore_link_read", new Dictionary<string, object?>
        {
            ["action"] = "ping",
            ["socket"] = _socketPath,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ping.GetProperty("ok").GetBoolean(), Is.True, ping.ToString());
            Assert.That(ping.GetProperty("action").GetString(), Is.EqualTo("ping"));
            Assert.That(ping.GetProperty("result").GetProperty("pong").GetBoolean(), Is.True);
        }

        var overview = await CallJsonAsync(client, "subcore_link_read", new Dictionary<string, object?>
        {
            ["action"] = "overview",
            ["socket"] = _socketPath,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(overview.GetProperty("ok").GetBoolean(), Is.True, overview.ToString());
            Assert.That(overview.GetProperty("result").GetProperty("colonist_count").GetInt32(), Is.EqualTo(3));
        }

        var spawn = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "spawn",
            ["socket"] = _socketPath,
            ["target"] = "Steel",
            ["count"] = 25,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(spawn.GetProperty("ok").GetBoolean(), Is.True, spawn.ToString());
            Assert.That(spawn.GetProperty("action").GetString(), Is.EqualTo("spawn"));
            Assert.That(spawn.GetProperty("result").GetProperty("def").GetString(), Is.EqualTo("Steel"));
        }

        var pawn = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "pawn",
            ["socket"] = _socketPath,
            ["target"] = "Val",
            ["op"] = "add_hediff",
            ["hediff"] = "Flu",
            ["severity"] = 0.4,
        });
        var pawnDraft = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "pawn",
            ["socket"] = _socketPath,
            ["target"] = "Val",
            ["op"] = "draft",
        });
        var pawnUndraft = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "pawn",
            ["socket"] = _socketPath,
            ["target"] = "Val",
            ["op"] = "undraft",
        });
        var pawnBadSeverityAction = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "pawn",
            ["socket"] = _socketPath,
            ["target"] = "Val",
            ["op"] = "heal",
            ["severity"] = 0.4,
        });
        var pawnBadSeverityValue = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "pawn",
            ["socket"] = _socketPath,
            ["target"] = "Val",
            ["op"] = "add_hediff",
            ["hediff"] = "Flu",
            ["severity"] = 0.0,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(pawn.GetProperty("ok").GetBoolean(), Is.True, pawn.ToString());
            Assert.That(pawn.GetProperty("result").GetProperty("action").GetString(), Is.EqualTo("add_hediff"));
            Assert.That(pawn.GetProperty("result").GetProperty("hediff").GetString(), Is.EqualTo("Flu"));
            Assert.That(pawn.GetProperty("result").GetProperty("severity").GetDouble(), Is.EqualTo(0.4).Within(1e-6));

            Assert.That(pawnDraft.GetProperty("ok").GetBoolean(), Is.True, pawnDraft.ToString());
            Assert.That(pawnDraft.GetProperty("result").GetProperty("action").GetString(), Is.EqualTo("draft"));

            Assert.That(pawnUndraft.GetProperty("ok").GetBoolean(), Is.True, pawnUndraft.ToString());
            Assert.That(pawnUndraft.GetProperty("result").GetProperty("action").GetString(), Is.EqualTo("undraft"));

            Assert.That(pawnBadSeverityAction.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(
                pawnBadSeverityAction.GetProperty("error").GetString(),
                Is.EqualTo("Parameter 'severity' is only valid for 'add_hediff', not 'heal'."));

            Assert.That(pawnBadSeverityValue.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(
                pawnBadSeverityValue.GetProperty("error").GetString(),
                Is.EqualTo("Parameter 'severity' must be a finite number greater than 0."));
        }

        var incidentDefault = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "incident",
            ["socket"] = _socketPath,
            ["target"] = "RaidEnemy",
            ["points"] = 500,
        });
        var incidentUnforced = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "incident",
            ["socket"] = _socketPath,
            ["target"] = "RaidEnemy",
            ["force"] = false,
        });
        var incidentForced = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "incident",
            ["socket"] = _socketPath,
            ["target"] = "RaidEnemy",
            ["force"] = true,
        });

        var tools = await client.ListToolsAsync();
        var linkActSchema = tools.Single(t => t.Name == "subcore_link_act").ProtocolTool.InputSchema.GetProperty("properties");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(incidentDefault.GetProperty("ok").GetBoolean(), Is.True, incidentDefault.ToString());
            Assert.That(incidentDefault.GetProperty("result").GetProperty("def").GetString(), Is.EqualTo("RaidEnemy"));
            Assert.That(incidentDefault.GetProperty("result").GetProperty("forced").GetBoolean(), Is.True);

            Assert.That(incidentUnforced.GetProperty("ok").GetBoolean(), Is.True, incidentUnforced.ToString());
            Assert.That(incidentUnforced.GetProperty("result").GetProperty("forced").GetBoolean(), Is.False);

            Assert.That(incidentForced.GetProperty("ok").GetBoolean(), Is.True, incidentForced.ToString());
            Assert.That(incidentForced.GetProperty("result").GetProperty("forced").GetBoolean(), Is.True);

            var forceProp = linkActSchema.GetProperty("force");
            Assert.That(forceProp.GetProperty("default").GetBoolean(), Is.True);
            Assert.That(forceProp.GetProperty("description").GetString(), Does.Contain("true"));

            var opProp = linkActSchema.GetProperty("op");
            Assert.That(opProp.GetProperty("description").GetString(), Does.Contain("draft").And.Contain("undraft"));

            var severityProp = linkActSchema.GetProperty("severity");
            Assert.That(severityProp.GetProperty("description").GetString(), Is.Not.Empty);
        }
    }

    [Test]
    public async Task Scenario_validate_and_run_via_socket_passes()
    {
        using var transport = CreateMockTransport(_socketPath);
        transport.Start();

        var scenarioFile = Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "..", "fixtures", "Storyteller", "Scenarios", "pacing.yaml");
        scenarioFile = Path.GetFullPath(scenarioFile);
        Assert.That(File.Exists(scenarioFile), Is.True, $"Missing fixture: {scenarioFile}");

        await using var client = await ConnectAsync();

        var validate = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "validate",
            ["file"] = scenarioFile,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(validate.GetProperty("ok").GetBoolean(), Is.True, validate.ToString());
            Assert.That(validate.GetProperty("name").GetString(), Is.EqualTo("storyteller-pacing"));
        }

        var run = await CallJsonAsync(client, "subcore_scenario", new Dictionary<string, object?>
        {
            ["action"] = "run",
            ["file"] = scenarioFile,
            ["socket"] = _socketPath,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(run.GetProperty("ok").GetBoolean(), Is.True, run.ToString());
            Assert.That(run.GetProperty("seeds_passed").GetInt32(), Is.EqualTo(1));
            Assert.That(run.GetProperty("text").GetString(), Does.Contain("[PASS]"));
        }
    }

    [Test]
    public async Task Capture_window_with_inline_returns_image_content_block()
    {
        using var transport = CreateMockTransport(_socketPath);
        transport.Start();

        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync("subcore_capture", new Dictionary<string, object?>
        {
            ["action"] = "window",
            ["target"] = "Dialog_ModSettings",
            ["socket"] = _socketPath,
            ["inline"] = true,
        });

        var textBlock = result.Content.OfType<TextContentBlock>().Single();
        using var doc = JsonDocument.Parse(textBlock.Text);
        var root = doc.RootElement;
        var imageBlocks = result.Content.OfType<ImageContentBlock>().ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True, textBlock.Text);
            Assert.That(root.GetProperty("images").GetArrayLength(), Is.EqualTo(1));
            Assert.That(imageBlocks, Has.Count.EqualTo(1));
            Assert.That(imageBlocks[0].MimeType, Is.EqualTo("image/png"));
            Assert.That(imageBlocks[0].DecodedData.Length, Is.GreaterThan(0));
        }
    }

    [Test]
    public async Task Harmony_runtime_conflicts_analyzes_live_patches()
    {
        using var transport = CreateMockTransport(_socketPath);
        transport.Start();

        await using var client = await ConnectAsync();

        var result = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "conflicts",
            ["runtime"] = true,
            ["all"] = true,
            ["socket"] = _socketPath,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("ok").GetBoolean(), Is.True, result.ToString());
            Assert.That(result.GetProperty("runtime").GetBoolean(), Is.True);
            Assert.That(result.GetProperty("conflicting_method_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
            Assert.That(result.GetProperty("text").GetString(), Does.Contain("RimWorld.TickManager.DoSingleTick"));
        }
    }

    [Test]
    public async Task Project_new_verify_lint_docs_check_and_publish_dry_run_work_end_to_end()
    {
        await using var client = await ConnectAsync();

        var created = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "new",
            ["name"] = "Sample Mod",
            ["author"] = "Tester",
            ["package_id"] = "tester.samplemod",
            ["template"] = "xml",
        });
        Assert.That(created.GetProperty("ok").GetBoolean(), Is.True, created.ToString());
        var modRoot = created.GetProperty("mod_root").GetString()!;
        Assert.That(Directory.Exists(modRoot), Is.True);

        WriteValidPng(Path.Combine(modRoot, "1.7", "Textures", "Things", "Item", "Resource", "Steel.png"), 16, 16);

        var lint = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "lint",
            ["mod"] = modRoot,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lint.GetProperty("ok").GetBoolean(), Is.True, lint.ToString());
            Assert.That(lint.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
        }

        var docsCheck = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
        {
            ["action"] = "docs_check",
            ["mod"] = modRoot,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(docsCheck.GetProperty("ok").GetBoolean(), Is.True, docsCheck.ToString());
            Assert.That(docsCheck.GetProperty("pages_checked").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }

        var previewPath = Path.Combine(modRoot, "About", "Preview.png");
        WriteValidPng(previewPath, 32, 32);

        var publish = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "publish",
            ["mod"] = modRoot,
            ["bump"] = "patch",
            ["dry_run"] = true,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(publish.GetProperty("ok").GetBoolean(), Is.True, publish.ToString());
            Assert.That(publish.GetProperty("dry_run").GetBoolean(), Is.True);
            Assert.That(publish.GetProperty("new_version").GetString(), Is.EqualTo("0.1.1"));
        }
    }

    [Test]
    public async Task Diff_builds_lists_indexed_builds()
    {
        await using var client = await ConnectAsync();

        var builds = await CallJsonAsync(client, "subcore_diff", new Dictionary<string, object?>
        {
            ["action"] = "builds",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(builds.GetProperty("ok").GetBoolean(), Is.True, builds.ToString());
            Assert.That(builds.GetProperty("action").GetString(), Is.EqualTo("builds"));
            Assert.That(builds.GetProperty("builds").ValueKind, Is.EqualTo(JsonValueKind.Array));
        }
    }

    private static LinkSocketTransport CreateMockTransport(string socketPath) =>
        new(
            socketPath,
            (req, _) =>
            {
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
                            LinkMethods.Ping,
                            LinkMethods.StateOverview,
                            LinkMethods.StateStoryteller,
                            LinkMethods.ActSpawn,
                            LinkMethods.ActIncident,
                            LinkMethods.ActPawn,
                            LinkMethods.SimSetup,
                            LinkMethods.SimAdvance,
                            LinkMethods.CaptureWindowsList,
                            LinkMethods.CaptureWindow,
                            LinkMethods.HarmonyPatches,
                        ]),
                    LinkMethods.Ping => new LinkPingResult(
                        Pong: true,
                        MainThreadId: 1,
                        IsMainThread: true,
                        FrameCount: 100,
                        ProgramState: "Playing",
                        TicksGame: 6_000_000,
                        UptimeSeconds: 12.5),
                    LinkMethods.StateOverview => new
                    {
                        ticks_game = 6_000_000,
                        colonist_count = 3,
                        wealth_total = 10_000.0,
                        program_state = "Playing",
                    },
                    LinkMethods.StateStoryteller => new
                    {
                        storyteller_def = "SubcoreFixture_Storyteller",
                        incident_counts = new { queued = 0 },
                    },
                    LinkMethods.ActSpawn => new
                    {
                        ok = true,
                        def = req.Params!.Value.GetProperty("def").GetString(),
                        count = req.Params.Value.TryGetProperty("count", out var c) ? c.GetInt32() : 1,
                    },
                    LinkMethods.ActIncident => new
                    {
                        ok = true,
                        def = req.Params!.Value.GetProperty("def").GetString(),
                        forced = req.Params.Value.GetProperty("forced").GetBoolean(),
                    },
                    LinkMethods.ActPawn => new
                    {
                        ok = true,
                        action = req.Params!.Value.GetProperty("action").GetString(),
                        hediff = req.Params.Value.TryGetProperty("hediff", out var h) ? h.GetString() : null,
                        severity = req.Params.Value.TryGetProperty("severity", out var s) ? s.GetDouble() : (double?)null,
                    },
                    LinkMethods.SimSetup => new { ok = true },
                    LinkMethods.SimAdvance => new
                    {
                        ok = true,
                        ticks_advanced = 6_000_000,
                        days_advanced = 100.0,
                        ticks_game = 6_000_000,
                        wall_seconds = 0.5,
                        mean_tps = 12000.0,
                        min_tps = 9000.0,
                        timed_out = false,
                        incident_counts = new Dictionary<string, int>
                        {
                            ["VisitorGroup"] = 5,
                        },
                    },
                    LinkMethods.CaptureWindow => HandleCaptureWindow(req),
                    LinkMethods.HarmonyPatches => new
                    {
                        harmony_loaded = true,
                        harmony_version = "3.0.0",
                        total_methods = 1,
                        total_patches = 2,
                        methods = new object[]
                        {
                            new
                            {
                                target_method = "RimWorld.TickManager.DoSingleTick",
                                target_assembly = "Assembly-CSharp",
                                patches = new object[]
                                {
                                    new
                                    {
                                        kind = "Prefix",
                                        owner = "author.moda",
                                        mod_package_id = "author.moda",
                                        assembly_name = "ModA",
                                        patch_class = "ModA.TickPatch",
                                        patch_method = "Prefix",
                                        priority = 400,
                                        index = 0,
                                        before = Array.Empty<string>(),
                                        after = Array.Empty<string>(),
                                        unchecked_reference_binding = false,
                                    },
                                    new
                                    {
                                        kind = "Postfix",
                                        owner = "author.modb",
                                        mod_package_id = "author.modb",
                                        assembly_name = "ModB",
                                        patch_class = "ModB.TickPatch",
                                        patch_method = "Postfix",
                                        priority = 400,
                                        index = 1,
                                        before = Array.Empty<string>(),
                                        after = Array.Empty<string>(),
                                        unchecked_reference_binding = false,
                                    },
                                },
                            },
                        },
                    },
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };

                return Task.FromResult<object?>(result);
            });

    private static object HandleCaptureWindow(LinkRpcRequest req)
    {
        var outputPath = req.Params!.Value.GetProperty("output_path").GetString()!;
        WriteValidPng(outputPath, 200, 100);
        return new
        {
            ok = true,
            path = outputPath,
            window = new
            {
                type = "RimWorld.Dialog_ModSettings",
                name = "Dialog_ModSettings",
                rect = new { x = 0.0, y = 0.0, width = 200.0, height = 100.0 },
                pixel_rect = new { x = 0, y = 0, width = 200, height = 100 },
            },
            screen_width = 200,
            screen_height = 100,
            ui_scale = 1.0,
            bytes = new FileInfo(outputPath).Length,
        };
    }

    private static void WriteValidPng(string path, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 40;
            pixels[i + 1] = 120;
            pixels[i + 2] = 200;
            pixels[i + 3] = 255;
        }
        PngHelper.EncodeFile(new PngImage(width, height, pixels), path);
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

    private Task<McpClient> ConnectAsync()
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-test",
            Command = "dotnet",
            Arguments = [serverDll],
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
        return McpClient.CreateAsync(transport);
    }
}
