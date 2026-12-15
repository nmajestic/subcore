using System.Collections.Concurrent;
using System.CommandLine;
using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[NonParallelizable]
public class UiTreeAndHeadlessCaptureTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-uitree-headless-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public void UiLayoutAnalyzer_detects_sibling_window_and_widget_overlaps_respecting_layers()
    {
        var snapshot = new UiLayoutSnapshot(
            ScreenWidth: 1280,
            ScreenHeight: 720,
            UiScale: 1.0,
            Windows:
            [
                new UiWindowNode(
                    Index: 0,
                    Type: "RimWorld.MainTabWindow_Inspect",
                    Name: "MainTabWindow_Inspect",
                    Rect: new UiRect(0, 500, 432, 200),
                    Layer: "GameUI",
                    DoCloseX: true,
                    ForcePause: false,
                    Draggable: false,
                    Resizeable: false),
                new UiWindowNode(
                    Index: 1,
                    Type: "RimWorld.Dialog_ModSettings",
                    Name: "Dialog_ModSettings",
                    Rect: new UiRect(100, 100, 600, 500),
                    Layer: "Dialog",
                    DoCloseX: true,
                    ForcePause: true,
                    Draggable: true,
                    Resizeable: false,
                    Title: "Mod Settings",
                    Widgets:
                    [
                        new UiWidgetNode("rect", "leftPanel", Rect: new UiRect(10, 40, 260, 400)),
                        new UiWidgetNode("rect", "rightPanel", Rect: new UiRect(250, 40, 300, 400)),
                    ]),
                new UiWindowNode(
                    Index: 2,
                    Type: "MyMod.Dialog_Inspector",
                    Name: "Dialog_Inspector",
                    Rect: new UiRect(500, 200, 400, 300),
                    Layer: "Dialog",
                    DoCloseX: true,
                    ForcePause: false,
                    Draggable: true,
                    Resizeable: true),
            ]);

        var report = UiLayoutAnalyzer.Analyze(snapshot);

        var overlaps = report.Warnings.Where(w => w.Code == UiLayoutAnalyzer.CodeOverlap).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            // Dialog_ModSettings overlaps Dialog_Inspector (same Dialog layer) AND leftPanel overlaps rightPanel.
            // MainTabWindow_Inspect (GameUI) overlapping Dialog_ModSettings (Dialog) must NOT warn.
            Assert.That(overlaps, Has.Count.EqualTo(2));
            Assert.That(overlaps.Any(w => w.Target == "[1] Dialog_ModSettings" && w.RelatedTarget == "[2] Dialog_Inspector"), Is.True);
            Assert.That(overlaps.Any(w => w.Target == "[1] Dialog_ModSettings.leftPanel" && w.RelatedTarget == "[1] Dialog_ModSettings.rightPanel"), Is.True);
            Assert.That(overlaps.Any(w => w.Target.Contains("MainTabWindow_Inspect", StringComparison.Ordinal)), Is.False);
        }
    }

    [Test]
    public void UiLayoutAnalyzer_detects_viewport_clipping_and_offscreen_windows()
    {
        var snapshot = new UiLayoutSnapshot(
            ScreenWidth: 1280,
            ScreenHeight: 720,
            UiScale: 1.0,
            Windows:
            [
                new UiWindowNode(0, "RimWorld.OkWindow", "OkWindow", new UiRect(20, 20, 400, 300), "Dialog", true, false, false, false),
                new UiWindowNode(1, "MyMod.ClippedRight", "ClippedRight", new UiRect(1000, 100, 400, 300), "SubSuper", true, false, false, false),
                new UiWindowNode(2, "MyMod.ClippedTopLeft", "ClippedTopLeft", new UiRect(-25, -10, 200, 200), "GameUI", false, false, false, false),
                new UiWindowNode(3, "MyMod.CompletelyOffscreen", "CompletelyOffscreen", new UiRect(1400, 100, 300, 200), "Super", false, false, false, false),
            ]);

        var report = UiLayoutAnalyzer.Analyze(snapshot);

        using (Assert.EnterMultipleScope())
        {
            var clipped = report.Warnings.Where(w => w.Code == UiLayoutAnalyzer.CodeClipped).ToList();
            var offscreen = report.Warnings.Where(w => w.Code == UiLayoutAnalyzer.CodeOffscreen).ToList();

            Assert.That(clipped, Has.Count.EqualTo(2));
            Assert.That(clipped.Single(w => w.Target == "[1] ClippedRight").Message, Does.Contain("right"));
            Assert.That(clipped.Single(w => w.Target == "[2] ClippedTopLeft").Message, Does.Contain("left").And.Contain("top"));

            Assert.That(offscreen, Has.Count.EqualTo(1));
            Assert.That(offscreen[0].Target, Is.EqualTo("[3] CompletelyOffscreen"));
            Assert.That(report.Warnings.Any(w => w.Target == "[0] OkWindow"), Is.False);
        }
    }

    [Test]
    public void UiLayoutAnalyzer_detects_zero_and_negative_rects_on_windows_and_widgets()
    {
        var snapshot = new UiLayoutSnapshot(
            ScreenWidth: 1280,
            ScreenHeight: 720,
            UiScale: 1.0,
            Windows:
            [
                new UiWindowNode(0, "MyMod.ZeroWidth", "ZeroWidth", new UiRect(100, 100, 0, 200), "Dialog", true, false, false, false),
                new UiWindowNode(1, "MyMod.NegativeHeight", "NegativeHeight", new UiRect(100, 100, 300, -40), "Dialog", true, false, false, false),
                new UiWindowNode(
                    Index: 2,
                    Type: "MyMod.BadWidgetHost",
                    Name: "BadWidgetHost",
                    Rect: new UiRect(100, 100, 500, 400),
                    Layer: "SubSuper",
                    DoCloseX: true,
                    ForcePause: false,
                    Draggable: false,
                    Resizeable: false,
                    Widgets:
                    [
                        new UiWidgetNode("rect", "collapsedRow", Rect: new UiRect(0, 10, 400, 0)),
                        new UiWidgetNode("rect", "invertedCol", Rect: new UiRect(10, 20, -15, 30)),
                    ]),
            ]);

        var report = UiLayoutAnalyzer.Analyze(snapshot);

        var degenerate = report.Warnings.Where(w => w.Code == UiLayoutAnalyzer.CodeZeroOrNegativeRect).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(degenerate, Has.Count.EqualTo(4));
            Assert.That(degenerate.All(w => w.Severity == "error"), Is.True);
            Assert.That(degenerate.Select(w => w.Target), Is.EquivalentTo(new[]
            {
                "[0] ZeroWidth",
                "[1] NegativeHeight",
                "[2] BadWidgetHost.collapsedRow",
                "[2] BadWidgetHost.invertedCol",
            }));
        }
    }

    [Test]
    public void UiLayoutAnalyzer_flags_nan_and_infinity_rects_and_sanitizes_report_for_json_serialization()
    {
        var snapshot = new UiLayoutSnapshot(
            ScreenWidth: 1280,
            ScreenHeight: 720,
            UiScale: 1.0,
            Windows:
            [
                new UiWindowNode(0, "MyMod.NanOrigin", "NanOrigin", new UiRect(double.NaN, 50, 300, 200), "Dialog", true, false, false, false),
                new UiWindowNode(1, "MyMod.InfiniteWidth", "InfiniteWidth", new UiRect(10, 20, double.PositiveInfinity, 150), "Dialog", true, false, false, false),
                new UiWindowNode(
                    Index: 2,
                    Type: "MyMod.BadWidgetHost",
                    Name: "BadWidgetHost",
                    Rect: new UiRect(100, 100, 500, 400),
                    Layer: "SubSuper",
                    DoCloseX: true,
                    ForcePause: false,
                    Draggable: false,
                    Resizeable: false,
                    Widgets:
                    [
                        new UiWidgetNode("rect", "infHeightRect", Rect: new UiRect(10, 20, 120, double.NegativeInfinity)),
                        new UiWidgetNode("scroll_view", "nanScroll", ScrollX: double.NaN, ScrollY: double.PositiveInfinity),
                    ]),
            ]);

        var report = UiLayoutAnalyzer.Analyze(snapshot);
        var degenerate = report.Warnings.Where(w => w.Code == UiLayoutAnalyzer.CodeZeroOrNegativeRect).ToList();

        string json = string.Empty;
        Assert.DoesNotThrow(() => json = JsonSerializer.Serialize(report, LinkProtocol.JsonOptions));

        using var doc = JsonDocument.Parse(json);
        var roundTripped = UiLayoutAnalyzer.TryDeserializeReport(doc.RootElement);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(degenerate, Has.Count.EqualTo(3));
            Assert.That(degenerate.All(w => w.Severity == "error"), Is.True);
            Assert.That(degenerate.Select(w => w.Target), Is.EquivalentTo(new[]
            {
                "[0] NanOrigin",
                "[1] InfiniteWidth",
                "[2] BadWidgetHost.infHeightRect",
            }));

            Assert.That(report.Windows[0].Rect, Is.EqualTo(new UiRect(0, 50, 300, 200)));
            Assert.That(report.Windows[1].Rect, Is.EqualTo(new UiRect(10, 20, 0, 150)));
            Assert.That(report.Windows[2].Widgets![0].Rect, Is.EqualTo(new UiRect(10, 20, 120, 0)));
            Assert.That(report.Windows[2].Widgets![1].ScrollX, Is.EqualTo(0.0));
            Assert.That(report.Windows[2].Widgets![1].ScrollY, Is.EqualTo(0.0));
            Assert.That(roundTripped, Is.Not.Null);
        }

        // Non-finite viewport/scale inputs must also serialize cleanly without throwing.
        var nonFiniteViewportReport = UiLayoutAnalyzer.Analyze(new UiLayoutSnapshot(
            ScreenWidth: double.NaN,
            ScreenHeight: double.PositiveInfinity,
            UiScale: double.NegativeInfinity,
            Windows: []));

        Assert.DoesNotThrow(() => JsonSerializer.Serialize(nonFiniteViewportReport, LinkProtocol.JsonOptions));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(nonFiniteViewportReport.ScreenWidth, Is.EqualTo(0.0));
            Assert.That(nonFiniteViewportReport.ScreenHeight, Is.EqualTo(0.0));
            Assert.That(nonFiniteViewportReport.UiScale, Is.EqualTo(0.0));
        }
    }

    [Test]
    public void UiLayoutAnalyzer_caps_windows_and_widgets_with_left_out_counts_and_compact_json()
    {
        var windows = Enumerable.Range(0, 25)
            .Select(i => new UiWindowNode(
                Index: i,
                Type: $"MyMod.Window_{i:D2}",
                Name: $"Window_{i:D2}",
                Rect: new UiRect((i % 5) * 200, (i / 5) * 120, 180, 100),
                Layer: $"Layer_{i}",
                DoCloseX: true,
                ForcePause: false,
                Draggable: false,
                Resizeable: false,
                Widgets: Enumerable.Range(0, 4)
                    .Select(j => new UiWidgetNode("scroll_view", $"scroll_{j}", ScrollX: 0, ScrollY: j * 10))
                    .ToList()))
            .ToList();

        var snapshot = new UiLayoutSnapshot(1280, 720, 1.0, windows);
        var report = UiLayoutAnalyzer.Analyze(snapshot);

        var filtered = UiLayoutAnalyzer.Analyze(snapshot, new UiLayoutOptions(WindowFilter: "Window_0", MaxWindows: 5));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.TotalWindows, Is.EqualTo(25));
            Assert.That(report.ReturnedWindows, Is.EqualTo(UiLayoutAnalyzer.DefaultMaxWindows));
            Assert.That(report.LeftOut, Is.EqualTo(5));
            Assert.That(report.Windows, Has.Count.EqualTo(20));

            // 20 returned windows * 4 widgets = 80 total widgets -> capped at 60 with 20 left out.
            Assert.That(report.TotalWidgets, Is.EqualTo(80));
            Assert.That(report.ReturnedWidgets, Is.EqualTo(UiLayoutAnalyzer.DefaultMaxWidgets));
            Assert.That(report.WidgetsLeftOut, Is.EqualTo(20));
            Assert.That(report.Windows.Sum(w => w.Widgets?.Count ?? 0), Is.EqualTo(60));

            // Window_00..Window_09 -> 10 matches, capped at 5 -> 5 left out.
            Assert.That(filtered.TotalWindows, Is.EqualTo(10));
            Assert.That(filtered.ReturnedWindows, Is.EqualTo(5));
            Assert.That(filtered.LeftOut, Is.EqualTo(5));
        }

        // Typical 2-window report stays compact (~200-400 tokens).
        var typical = UiLayoutAnalyzer.Analyze(new UiLayoutSnapshot(
            1280,
            720,
            1.0,
            [
                new UiWindowNode(0, "RimWorld.MainTabWindow_Inspect", "MainTabWindow_Inspect", new UiRect(0, 520, 432, 200), "GameUI", true, false, false, false),
                new UiWindowNode(1, "RimWorld.Dialog_ModSettings", "Dialog_ModSettings", new UiRect(100, 50, 1080, 620), "Dialog", true, true, true, false, "Mod Settings"),
            ]));
        var json = JsonSerializer.Serialize(typical, LinkProtocol.JsonOptions);
        Assert.That(json.Length, Is.LessThan(1800), $"Expected compact JSON payload, got {json.Length} chars: {json}");
    }

    [Test]
    public void GameLauncher_ResolveLaunchCommand_handles_hidden_visible_virtual_and_xvfb_fallback()
    {
        const string exe = "/games/RimWorld/RimWorld";
        var warnings = new List<string>();

        // 1. Default hidden mode: exact backwards-compatible -NoWindow, never wraps with Xvfb.
        var hidden = GameLauncher.ResolveLaunchCommand(
            exe,
            new LaunchOptions(),
            findTool: name => $"/usr/bin/{name}",
            isLinux: true,
            warn: warnings.Add);

        // 2. Visible mode (legacy ShowWindow=true): no -NoWindow, no Xvfb.
        var visible = GameLauncher.ResolveLaunchCommand(
            exe,
            new LaunchOptions { ShowWindow = true, Map = false },
            findTool: name => $"/usr/bin/{name}",
            isLinux: true,
            warn: warnings.Add);

        // 3. Explicit --window virtual when xvfb-run and Xvfb exist on PATH.
        var virtualWithXvfb = GameLauncher.ResolveLaunchCommand(
            exe,
            new LaunchOptions { Window = WindowMode.Virtual, VirtualScreenSpec = "1600x900x24" },
            findTool: name => name is "xvfb-run" or "Xvfb" ? $"/usr/bin/{name}" : null,
            isLinux: true,
            warn: warnings.Add);

        // 4. Explicit --window virtual when Xvfb is NOT installed -> falls back to -NoWindow with warning.
        var virtualFallbackWarnings = new List<string>();
        var virtualNoXvfb = GameLauncher.ResolveLaunchCommand(
            exe,
            new LaunchOptions { Window = WindowMode.Virtual },
            findTool: _ => null,
            isLinux: true,
            warn: virtualFallbackWarnings.Add);

        // 5. HeadlessCapture=true on Linux with Hidden window auto-wraps when Xvfb exists, falls back when absent.
        var autoVirtual = GameLauncher.ResolveLaunchCommand(
            exe,
            new LaunchOptions { HeadlessCapture = true },
            findTool: name => name is "xvfb-run" or "Xvfb" ? $"/usr/bin/{name}" : null,
            isLinux: true,
            warn: warnings.Add);

        var autoFallbackWarnings = new List<string>();
        var autoFallback = GameLauncher.ResolveLaunchCommand(
            exe,
            new LaunchOptions { HeadlessCapture = true },
            findTool: name => name == "xvfb-run" ? "/usr/bin/xvfb-run" : null,
            isLinux: true,
            warn: autoFallbackWarnings.Add);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(warnings, Is.Empty);

            Assert.That(hidden.FileName, Is.EqualTo(exe));
            Assert.That(hidden.Arguments, Is.EqualTo(new[] { "-NoCrashDialog", "-quicktest", "-NoWindow" }));
            Assert.That(hidden.UsesVirtualDisplay, Is.False);

            Assert.That(visible.FileName, Is.EqualTo(exe));
            Assert.That(visible.Arguments, Is.EqualTo(new[] { "-NoCrashDialog" }));
            Assert.That(visible.UsesVirtualDisplay, Is.False);

            Assert.That(virtualWithXvfb.FileName, Is.EqualTo("/usr/bin/xvfb-run"));
            Assert.That(virtualWithXvfb.Arguments, Is.EqualTo(new[]
            {
                "--auto-servernum",
                "--server-args",
                "-screen 0 1600x900x24",
                exe,
                "-NoCrashDialog",
                "-quicktest",
            }));
            Assert.That(virtualWithXvfb.Arguments, Does.Not.Contain("-NoWindow"));
            Assert.That(virtualWithXvfb.Environment["WAYLAND_DISPLAY"], Is.EqualTo(string.Empty));
            Assert.That(virtualWithXvfb.UsesVirtualDisplay, Is.True);

            Assert.That(virtualNoXvfb.FileName, Is.EqualTo(exe));
            Assert.That(virtualNoXvfb.Arguments, Is.EqualTo(new[] { "-NoCrashDialog", "-quicktest", "-NoWindow" }));
            Assert.That(virtualNoXvfb.UsesVirtualDisplay, Is.False);
            Assert.That(virtualFallbackWarnings, Has.Count.EqualTo(1));
            Assert.That(virtualFallbackWarnings[0], Does.Contain("xvfb-run").And.Contain("falling back"));

            Assert.That(autoVirtual.FileName, Is.EqualTo("/usr/bin/xvfb-run"));
            Assert.That(autoVirtual.UsesVirtualDisplay, Is.True);
            Assert.That(autoVirtual.Arguments, Does.Not.Contain("-NoWindow"));

            Assert.That(autoFallback.FileName, Is.EqualTo(exe));
            Assert.That(autoFallback.Arguments, Does.Contain("-NoWindow"));
            Assert.That(autoFallback.UsesVirtualDisplay, Is.False);
            Assert.That(autoFallbackWarnings, Has.Count.EqualTo(1));
            Assert.That(autoFallbackWarnings[0], Does.Contain("Xvfb"));
        }
    }

    [Test]
    public void GameLauncher_virtual_display_launches_wrapped_game_and_stops_entire_process_group()
    {
        using var fakeGame = new FakeGame();
        var mod = ModRepo.Open(fakeGame.WriteMod("repo"));
        fakeGame.WriteMod("game/Mods/test.mod");

        var binDir = Directory.CreateDirectory(Path.Combine(_temp, "fake-bin")).FullName;
        var xvfbRunScript = Path.Combine(binDir, "xvfb-run");
        var xvfbScript = Path.Combine(binDir, "Xvfb");
        var xvfbChildPidFile = Path.Combine(_temp, "fake-xvfb.pid");
        var argsFile = Path.Combine(_temp, "captured-args.txt");

        // Fake xvfb-run spawns a background child (simulating Xvfb) in the same process group and runs the target binary.
        File.WriteAllText(xvfbRunScript, $$"""
            #!/bin/sh
            sleep 60 &
            echo $! > "{{xvfbChildPidFile}}"
            while [ $# -gt 0 ]; do
                case "$1" in
                    --auto-servernum) shift ;;
                    --server-args) shift 2 ;;
                    *) break ;;
                esac
            done
            export DISPLAY=":99"
            "$@"
            """);
        File.WriteAllText(xvfbScript, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(xvfbRunScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(xvfbScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        fakeGame.Does($"""echo "$* DISPLAY=$DISPLAY" > "{argsFile}" """ + "\n" + FakeGame.Ready);

        var config = new SubcoreConfig();
        var paths = new PathResolver(fakeGame.Host, config, new PathOverrides(GameDir: fakeGame.Folder));
        var warnings = new List<string>();
        var launcher = new GameLauncher(
            fakeGame.Host,
            config,
            paths,
            warnings.Add,
            findTool: name => name switch
            {
                "xvfb-run" => xvfbRunScript,
                "Xvfb" => xvfbScript,
                _ => null,
            });

        var launched = launcher.Launch(mod, new LaunchOptions { Window = WindowMode.Virtual }, default);
        var childPid = int.Parse(File.ReadAllText(xvfbChildPidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(launched.UsesVirtualDisplay, Is.True);
            Assert.That(
                warnings.Where(w =>
                    w.Contains("xvfb", StringComparison.OrdinalIgnoreCase)
                    || w.Contains("niri", StringComparison.OrdinalIgnoreCase)
                    || w.Contains("virtual", StringComparison.OrdinalIgnoreCase)),
                Is.Empty);
            Assert.That(File.ReadAllText(argsFile).Trim(), Is.EqualTo("-NoCrashDialog -quicktest DISPLAY=:99"));
            Assert.That(Directory.Exists($"/proc/{childPid}"), Is.True, "Simulated Xvfb child should be running.");
        }

        var stopResult = GameStopper.Stop(launched.Profile);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(stopResult.Outcome, Is.EqualTo(StopOutcome.Normal).Or.EqualTo(StopOutcome.Forced));
            Assert.That(TestProfile.Running(fakeGame.Host), Is.Empty);
            Assert.That(IsProcessAlive(childPid), Is.False, "Process-group cleanup must terminate Xvfb child process.");
        }
    }

    [Test]
    public async Task LinkCommand_ui_tree_json_and_text_forward_params_and_render_diagnostics()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "ui-tree-test");
        var recorded = new ConcurrentQueue<(string Method, JsonElement? Params)>();

        using var transport = CreateMockUiTreeTransport(socketPath, recorded);
        transport.Start();

        var (jsonCode, jsonOut, jsonErr) = await InvokeLinkAsync(
            ["link", "--socket", socketPath, "--json", "ui-tree", "--window", "Dialog", "--limit", "5"]);

        var (textCode, textOut, textErr) = await InvokeLinkAsync(
            ["link", "--socket", socketPath, "ui-tree"]);

        var requests = recorded.Where(r => r.Method != LinkMethods.Handshake).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(jsonCode, Is.EqualTo(0), jsonErr);
            Assert.That(textCode, Is.EqualTo(0), textErr);
            Assert.That(requests, Has.Count.EqualTo(2));
            Assert.That(requests[0].Method, Is.EqualTo(LinkMethods.StateUiTree));
            Assert.That(requests[0].Params!.Value.GetProperty("window").GetString(), Is.EqualTo("Dialog"));
            Assert.That(requests[0].Params!.Value.GetProperty("limit").GetInt32(), Is.EqualTo(5));

            using var doc = JsonDocument.Parse(jsonOut);
            var root = doc.RootElement;
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("screen_width").GetDouble(), Is.EqualTo(1280));
            Assert.That(root.GetProperty("screen_height").GetDouble(), Is.EqualTo(720));
            Assert.That(root.GetProperty("total_windows").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("left_out").GetInt32(), Is.EqualTo(0));
            Assert.That(root.GetProperty("windows")[0].GetProperty("name").GetString(), Is.EqualTo("Dialog_ModSettings"));
            Assert.That(root.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            Assert.That(root.GetProperty("warnings")[0].GetProperty("code").GetString(), Is.EqualTo(UiLayoutAnalyzer.CodeClipped));

            Assert.That(textOut, Does.Contain("UI tree:"));
            Assert.That(textOut, Does.Contain("Dialog_ModSettings"));
            Assert.That(textOut, Does.Contain("Warnings:"));
            Assert.That(textOut, Does.Contain(UiLayoutAnalyzer.CodeClipped));
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var closeParen = stat.LastIndexOf(')');
            if (closeParen < 0)
                return false;
            var rest = stat[(closeParen + 1)..].TrimStart();
            return rest.Length > 0 && rest[0] is not ('Z' or 'X');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> InvokeLinkAsync(string[] args)
    {
        var root = new RootCommand("Test root");
        root.Options.Add(new Option<bool>("--json") { Recursive = true });
        root.Subcommands.Add(LinkCommand.Create());

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();

        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        try
        {
            var parseResult = root.Parse(args);
            var code = await parseResult.InvokeAsync().ConfigureAwait(false);
            return (code, outWriter.ToString(), errWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    private static LinkSocketTransport CreateMockUiTreeTransport(
        string socketPath,
        ConcurrentQueue<(string Method, JsonElement? Params)> recorded)
    {
        var snapshot = new UiLayoutSnapshot(
            ScreenWidth: 1280,
            ScreenHeight: 720,
            UiScale: 1.0,
            Windows:
            [
                new UiWindowNode(
                    Index: 0,
                    Type: "RimWorld.MainTabWindow_Inspect",
                    Name: "MainTabWindow_Inspect",
                    Rect: new UiRect(0, 520, 432, 200),
                    Layer: "GameUI",
                    DoCloseX: true,
                    ForcePause: false,
                    Draggable: false,
                    Resizeable: false),
                new UiWindowNode(
                    Index: 1,
                    Type: "RimWorld.Dialog_ModSettings",
                    Name: "Dialog_ModSettings",
                    Rect: new UiRect(200, 100, 1150, 600),
                    Layer: "Dialog",
                    DoCloseX: true,
                    ForcePause: true,
                    Draggable: true,
                    Resizeable: false,
                    Title: "Mod Settings",
                    Widgets:
                    [
                        new UiWidgetNode("scroll_view", "scrollPosition", ScrollX: 0, ScrollY: 120),
                    ]),
            ]);

        return new LinkSocketTransport(
            socketPath,
            (req, _) =>
            {
                JsonElement? clonedParams = req.Params is { } p ? p.Clone() : null;
                recorded.Enqueue((req.Method, clonedParams));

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
                        [LinkMethods.Handshake, LinkMethods.StateUiTree]),
                    LinkMethods.StateUiTree => UiLayoutAnalyzer.Analyze(
                        snapshot,
                        new UiLayoutOptions(
                            WindowFilter: clonedParams is { } pr && pr.TryGetProperty("window", out var w) ? w.GetString() : null,
                            MaxWindows: clonedParams is { } pl && pl.TryGetProperty("limit", out var l) ? l.GetInt32() : UiLayoutAnalyzer.DefaultMaxWindows)),
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };

                return Task.FromResult<object?>(result);
            });
    }
}
