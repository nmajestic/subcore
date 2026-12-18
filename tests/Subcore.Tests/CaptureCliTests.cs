using System.CommandLine;
using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[NonParallelizable]
public class CaptureCliTests
{
    private string _temp = null!;
    private string? _previousCacheHome;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-capture-cli-").FullName;
        _previousCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _temp);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _previousCacheHome);
        Directory.Delete(_temp, recursive: true);
    }

    [Test]
    public void Windows_json_lists_open_windows()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        var (exitCode, stdout) = InvokeCapture("windows", "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0));
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("windows"));

        var windows = root.GetProperty("windows");
        Assert.That(windows.GetArrayLength(), Is.EqualTo(2));
        Assert.That(windows[0].GetProperty("type").GetString(), Is.EqualTo("RimWorld.MainTabWindow_Inspect"));
        Assert.That(windows[1].GetProperty("type").GetString(), Is.EqualTo("RimWorld.Dialog_ModSettings"));
    }

    [Test]
    public void Screen_json_writes_and_downscales_png()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        var (exitCode, stdout) = InvokeCapture("screen", "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0));
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("screen"));
        Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("screen"));

        var images = root.GetProperty("images");
        Assert.That(images.GetArrayLength(), Is.EqualTo(1));
        var imgPath = images[0].GetProperty("path").GetString()!;
        Assert.That(File.Exists(imgPath), Is.True);
        Assert.That(images[0].GetProperty("width").GetInt32(), Is.EqualTo(1280));
        Assert.That(images[0].GetProperty("height").GetInt32(), Is.EqualTo(720));

        var decoded = PngHelper.DecodeFile(imgPath);
        Assert.That(decoded.Width, Is.EqualTo(1280));
        Assert.That(decoded.Height, Is.EqualTo(720));
    }

    [Test]
    public void Window_json_crops_and_writes_png()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        var (exitCode, stdout) = InvokeCapture("window", "Dialog_ModSettings", "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0));
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("window"));
        Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("window"));

        var images = root.GetProperty("images");
        Assert.That(images.GetArrayLength(), Is.EqualTo(1));
        var imgPath = images[0].GetProperty("path").GetString()!;
        Assert.That(File.Exists(imgPath), Is.True);

        var decoded = PngHelper.DecodeFile(imgPath);
        Assert.That(decoded.Width, Is.EqualTo(1280));
        Assert.That(decoded.Height, Is.EqualTo(640));
        Assert.That(decoded.RgbaPixels[0], Is.EqualTo(0));
        Assert.That(decoded.RgbaPixels[1], Is.EqualTo(255));
        Assert.That(decoded.RgbaPixels[2], Is.EqualTo(0));
        Assert.That(decoded.RgbaPixels[3], Is.EqualTo(255));
    }

    [Test]
    public void Def_all_rotations_json_writes_four_pngs()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        var (exitCode, stdout) = InvokeCapture("def", "Table2x2c", "--all-rotations", "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0));
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("def"));
        Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("def"));

        var images = root.GetProperty("images");
        Assert.That(images.GetArrayLength(), Is.EqualTo(4));

        var labels = new List<string?>();
        foreach (var img in images.EnumerateArray())
        {
            labels.Add(img.GetProperty("label").GetString());
            var path = img.GetProperty("path").GetString()!;
            Assert.That(File.Exists(path), Is.True);
            var decoded = PngHelper.DecodeFile(path);
            Assert.That(decoded.Width, Is.EqualTo(256));
            Assert.That(decoded.Height, Is.EqualTo(256));
        }

        Assert.That(labels, Is.EqualTo(["south", "north", "east", "west"]));
    }

    [Test]
    public void Map_json_passes_coordinates_and_writes_png()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        JsonElement? capturedParams = null;

        using var transport = CreateMockTransport(socketPath, req =>
        {
            if (req.Method == LinkMethods.CaptureMap)
                capturedParams = req.Params?.Clone();
        });
        transport.Start();

        var (exitCode, stdout) = InvokeCapture(
            "map", "--x", "120", "--z", "85", "--zoom", "18.5", "--max-width", "800", "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0));
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("map"));

        var images = root.GetProperty("images");
        Assert.That(images.GetArrayLength(), Is.EqualTo(1));
        var imgPath = images[0].GetProperty("path").GetString()!;
        Assert.That(File.Exists(imgPath), Is.True);
        Assert.That(images[0].GetProperty("width").GetInt32(), Is.EqualTo(800));
        Assert.That(images[0].GetProperty("height").GetInt32(), Is.EqualTo(450));

        Assert.That(capturedParams, Is.Not.Null);
        Assert.That(capturedParams!.Value.GetProperty("x").GetInt32(), Is.EqualTo(120));
        Assert.That(capturedParams!.Value.GetProperty("z").GetInt32(), Is.EqualTo(85));
        Assert.That(capturedParams!.Value.GetProperty("zoom").GetSingle(), Is.EqualTo(18.5f));
    }

    [Test]
    public void Screen_and_windows_text_mode_print_concise_output()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        var outPath = Path.Combine(_temp, "custom-screen.png");
        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        var (winExit, winOut) = InvokeCapture("windows", "--socket", socketPath);
        Assert.That(winExit, Is.EqualTo(0));
        Assert.That(winOut, Does.Contain("RimWorld.MainTabWindow_Inspect"));
        Assert.That(winOut, Does.Contain("RimWorld.Dialog_ModSettings"));

        var (scrExit, scrOut) = InvokeCapture("screen", "--out", outPath, "--socket", socketPath);
        Assert.That(scrExit, Is.EqualTo(0));
        Assert.That(scrOut, Does.Contain(outPath));
        Assert.That(scrOut, Does.Contain("1280x720"));
        Assert.That(File.Exists(outPath), Is.True);
    }

    [Test]
    public async Task Windows_json_handles_cancellation_cleanly()
    {
        var socketPath = Path.Combine(_temp, "link.sock");
        using var cts = new CancellationTokenSource();
        using var transport = new LinkSocketTransport(
            socketPath,
            async (req, serverCt) =>
            {
                if (req.Method == LinkMethods.Handshake)
                {
                    return new LinkHandshakeResult(
                        LinkMarkers.ProtocolVersion,
                        LinkMarkers.LinkVersion,
                        "1.7.5028",
                        Environment.ProcessId,
                        "Playing",
                        true,
                        ["ludeon.rimworld", LinkMarkers.PackageId],
                        [LinkMethods.Handshake, LinkMethods.Ping, LinkMethods.CaptureWindowsList]);
                }

                if (req.Method == LinkMethods.CaptureWindowsList)
                {
                    cts.Cancel();
                    await Task.Delay(Timeout.Infinite, serverCt).ConfigureAwait(false);
                    return null;
                }

                throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'.");
            });
        transport.Start();

        var root = new RootCommand { CaptureCommand.Create() };
        root.Options.Add(new Option<bool>("--json") { Recursive = true });
        var parseResult = root.Parse(["capture", "windows", "--socket", socketPath, "--json"]);

        var originalOut = Console.Out;
        using var sw = new StringWriter();
        Console.SetOut(sw);
        int exitCode;
        try
        {
            exitCode = await parseResult.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                cts.Token);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        Assert.That(exitCode, Is.Not.EqualTo(0));
        using var doc = JsonDocument.Parse(sw.ToString());
        var rootJson = doc.RootElement;
        Assert.That(rootJson.GetProperty("ok").GetBoolean(), Is.False);
        Assert.That(rootJson.GetProperty("command").GetString(), Is.EqualTo("windows"));
        Assert.That(rootJson.GetProperty("error").GetString(), Does.Contain("cancel").IgnoreCase);
    }

    private static (int ExitCode, string Stdout) InvokeCapture(params string[] args)
    {
        var root = new RootCommand { CaptureCommand.Create() };
        root.Options.Add(new Option<bool>("--json") { Recursive = true });

        var parseResult = root.Parse(["capture", .. args]);
        var originalOut = Console.Out;
        using var sw = new StringWriter();
        Console.SetOut(sw);
        try
        {
            var exitCode = parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
            return (exitCode, sw.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    private static LinkSocketTransport CreateMockTransport(
        string socketPath,
        Action<LinkRpcRequest>? onRequest = null) =>
        new(
            socketPath,
            (req, _) =>
            {
                onRequest?.Invoke(req);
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
                            LinkMethods.CaptureWindowsList,
                            LinkMethods.CaptureScreen,
                            LinkMethods.CaptureWindow,
                            LinkMethods.CaptureDef,
                            LinkMethods.CaptureMap,
                        ]),
                    LinkMethods.CaptureWindowsList => new
                    {
                        ok = true,
                        windows = new object[]
                        {
                            new
                            {
                                index = 0,
                                type = "RimWorld.MainTabWindow_Inspect",
                                name = "MainTabWindow_Inspect",
                                rect = new { x = 0.0, y = 500.0, width = 432.0, height = 200.0 },
                                ui_scale = 2.0,
                                pixel_rect = new { x = 0, y = 1000, width = 864, height = 400 },
                            },
                            new
                            {
                                index = 1,
                                type = "RimWorld.Dialog_ModSettings",
                                name = "Dialog_ModSettings",
                                rect = new { x = 100.0, y = 50.0, width = 1400.0, height = 700.0 },
                                ui_scale = 1.0,
                                pixel_rect = new { x = 100, y = 50, width = 1400, height = 700 },
                            },
                        },
                    },
                    LinkMethods.CaptureScreen => HandleCaptureScreen(req),
                    LinkMethods.CaptureWindow => HandleCaptureWindow(req),
                    LinkMethods.CaptureDef => HandleCaptureDef(req),
                    LinkMethods.CaptureMap => HandleCaptureMap(req),
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };
                return Task.FromResult<object?>(result);
            });

    private static object HandleCaptureScreen(LinkRpcRequest req)
    {
        var outputPath = req.Params!.Value.GetProperty("output_path").GetString()!;
        WriteSolidPng(outputPath, 1600, 900, 30, 60, 180, 255);
        return new { ok = true, path = outputPath };
    }

    private static object HandleCaptureWindow(LinkRpcRequest req)
    {
        var outputPath = req.Params!.Value.GetProperty("output_path").GetString()!;
        const int cropX = 100;
        const int cropY = 50;
        const int cropW = 1400;
        const int cropH = 700;

        var pixels = new byte[1600 * 900 * 4];
        for (var y = 0; y < 900; y++)
        {
            for (var x = 0; x < 1600; x++)
            {
                var idx = ((y * 1600) + x) * 4;
                var inCrop = x >= cropX && x < cropX + cropW && y >= cropY && y < cropY + cropH;
                pixels[idx] = inCrop ? (byte)0 : (byte)255;
                pixels[idx + 1] = inCrop ? (byte)255 : (byte)0;
                pixels[idx + 2] = 0;
                pixels[idx + 3] = 255;
            }
        }

        PngHelper.EncodeFile(new PngImage(1600, 900, pixels), outputPath);

        return new
        {
            ok = true,
            path = outputPath,
            window_type = "RimWorld.Dialog_ModSettings",
            crop_rect = new { x = cropX, y = cropY, width = cropW, height = cropH },
        };
    }

    private static object HandleCaptureDef(LinkRpcRequest req)
    {
        var p = req.Params!.Value;
        var defName = p.GetProperty("def").GetString()!;
        var outputPath = p.GetProperty("output_path").GetString()!;
        var allRotations = p.TryGetProperty("all_rotations", out var allProp) && allProp.GetBoolean();
        var size = p.TryGetProperty("size", out var sizeProp) ? sizeProp.GetInt32() : 256;

        string[] rotations = allRotations ? ["south", "north", "east", "west"] : ["south"];
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var dir = Path.GetDirectoryName(outputPath);
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var ext = Path.GetExtension(outputPath);

        foreach (var rot in rotations)
        {
            var target = allRotations
                ? (string.IsNullOrEmpty(dir) ? $"{stem}_{rot}{ext}" : Path.Combine(dir, $"{stem}_{rot}{ext}"))
                : outputPath;
            WriteSolidPng(target, size, size, 120, 140, 160, 255);
            paths[rot] = target;
        }

        return new
        {
            ok = true,
            def = defName,
            kind = "thing",
            paths,
        };
    }

    private static object HandleCaptureMap(LinkRpcRequest req)
    {
        var outputPath = req.Params!.Value.GetProperty("output_path").GetString()!;
        WriteSolidPng(outputPath, 1600, 900, 40, 120, 60, 255);
        return new { ok = true, path = outputPath };
    }

    private static void WriteSolidPng(string path, int width, int height, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }

        PngHelper.EncodeFile(new PngImage(width, height, pixels), path);
    }
}
