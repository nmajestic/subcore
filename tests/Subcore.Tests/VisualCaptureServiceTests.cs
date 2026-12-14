using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class VisualCaptureServiceTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-visual-capture-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public async Task CaptureWindowAsync_crops_to_window_rect_downscales_and_includes_base64()
    {
        var host = CreateHost();
        var service = new VisualCaptureService(host);
        var socketPath = Path.Combine(_temp, "link.sock");

        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var result = await service.CaptureWindowAsync(
            client,
            window: "Dialog_ModSettings",
            maxWidth: VisualCaptureService.DefaultMaxWidth,
            includeBase64: true);

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Kind, Is.EqualTo("window"));
        Assert.That(result.Summary, Does.Contain("RimWorld.Dialog_ModSettings"));
        Assert.That(result.Images, Has.Count.EqualTo(1));

        var image = result.Images[0];
        Assert.That(File.Exists(image.Path), Is.True);
        Assert.That(image.Width, Is.EqualTo(1280));
        Assert.That(image.Height, Is.EqualTo(640));
        Assert.That(image.Bytes, Is.GreaterThan(0));
        Assert.That(image.Base64Png, Is.Not.Null.And.Not.Empty);

        var decodedFromBase64 = PngHelper.Decode(Convert.FromBase64String(image.Base64Png!));
        Assert.That(decodedFromBase64.Width, Is.EqualTo(1280));
        Assert.That(decodedFromBase64.Height, Is.EqualTo(640));
        // Inside the crop_rect (100, 50, 1400, 700), pixels are solid green (0, 255, 0, 255).
        Assert.That(decodedFromBase64.RgbaPixels[0], Is.EqualTo(0));
        Assert.That(decodedFromBase64.RgbaPixels[1], Is.EqualTo(255));
        Assert.That(decodedFromBase64.RgbaPixels[2], Is.EqualTo(0));
        Assert.That(decodedFromBase64.RgbaPixels[3], Is.EqualTo(255));
    }

    [Test]
    public async Task CaptureScreenAsync_downscales_to_max_width_and_allocates_cache_path()
    {
        var host = CreateHost();
        var service = new VisualCaptureService(host);
        var socketPath = Path.Combine(_temp, "link.sock");

        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var result = await service.CaptureScreenAsync(client, maxWidth: VisualCaptureService.DefaultMaxWidth);

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Kind, Is.EqualTo("screen"));
        Assert.That(result.Images, Has.Count.EqualTo(1));

        var image = result.Images[0];
        var expectedCacheDir = Path.Combine(_temp, "subcore", "captures");
        Assert.That(Path.GetDirectoryName(image.Path), Is.EqualTo(expectedCacheDir));
        Assert.That(Path.GetFileName(image.Path), Does.StartWith("screen-").And.EndWith(".png"));
        Assert.That(File.Exists(image.Path), Is.True);
        Assert.That(image.Width, Is.EqualTo(1280));
        Assert.That(image.Height, Is.EqualTo(720));
        Assert.That(image.Base64Png, Is.Null);

        var decoded = PngHelper.DecodeFile(image.Path);
        Assert.That(decoded.Width, Is.EqualTo(1280));
        Assert.That(decoded.Height, Is.EqualTo(720));
    }

    [Test]
    public async Task CaptureDefAsync_all_rotations_returns_all_four_images()
    {
        var host = CreateHost();
        var service = new VisualCaptureService(host);
        var socketPath = Path.Combine(_temp, "link.sock");

        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var result = await service.CaptureDefAsync(
            client,
            defName: "Table2x2c",
            allRotations: true,
            size: 256,
            includeBase64: true);

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Kind, Is.EqualTo("def"));
        Assert.That(result.Images, Has.Count.EqualTo(4));
        Assert.That(result.Images.Select(i => i.Label), Is.EqualTo(["south", "north", "east", "west"]));

        foreach (var image in result.Images)
        {
            Assert.That(File.Exists(image.Path), Is.True);
            Assert.That(image.Width, Is.EqualTo(256));
            Assert.That(image.Height, Is.EqualTo(256));
            Assert.That(image.Bytes, Is.GreaterThan(0));
            Assert.That(image.Base64Png, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public async Task ListWindowsAsync_parses_open_windows_metadata()
    {
        var host = CreateHost();
        var service = new VisualCaptureService(host);
        var socketPath = Path.Combine(_temp, "link.sock");

        using var transport = CreateMockTransport(socketPath);
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var windows = await service.ListWindowsAsync(client);

        Assert.That(windows, Has.Count.EqualTo(2));

        Assert.That(windows[0].Index, Is.EqualTo(0));
        Assert.That(windows[0].Type, Is.EqualTo("RimWorld.MainTabWindow_Inspect"));
        Assert.That(windows[0].Name, Is.EqualTo("MainTabWindow_Inspect"));
        Assert.That(windows[0].X, Is.EqualTo(0));
        Assert.That(windows[0].Y, Is.EqualTo(500));
        Assert.That(windows[0].Width, Is.EqualTo(432));
        Assert.That(windows[0].Height, Is.EqualTo(200));
        Assert.That(windows[0].PixelX, Is.EqualTo(0));
        Assert.That(windows[0].PixelY, Is.EqualTo(1000));
        Assert.That(windows[0].PixelWidth, Is.EqualTo(864));
        Assert.That(windows[0].PixelHeight, Is.EqualTo(400));

        Assert.That(windows[1].Index, Is.EqualTo(1));
        Assert.That(windows[1].Type, Is.EqualTo("RimWorld.Dialog_ModSettings"));
        Assert.That(windows[1].Name, Is.EqualTo("Dialog_ModSettings"));
    }

    [Test]
    public async Task CaptureMapAsync_passes_coordinates_and_downscales()
    {
        var host = CreateHost();
        var service = new VisualCaptureService(host);
        var socketPath = Path.Combine(_temp, "link.sock");
        JsonElement? capturedParams = null;

        using var transport = CreateMockTransport(socketPath, onRequest: req =>
        {
            if (req.Method == LinkMethods.CaptureMap)
                capturedParams = req.Params?.Clone();
        });
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var result = await service.CaptureMapAsync(client, x: 120, z: 85, zoom: 18.5f, maxWidth: 800);

        Assert.That(result.Ok, Is.True);
        Assert.That(result.Kind, Is.EqualTo("map"));
        Assert.That(result.Images, Has.Count.EqualTo(1));
        Assert.That(result.Images[0].Width, Is.EqualTo(800));
        Assert.That(result.Images[0].Height, Is.EqualTo(450));

        Assert.That(capturedParams, Is.Not.Null);
        Assert.That(capturedParams!.Value.GetProperty("x").GetInt32(), Is.EqualTo(120));
        Assert.That(capturedParams!.Value.GetProperty("z").GetInt32(), Is.EqualTo(85));
        Assert.That(capturedParams!.Value.GetProperty("zoom").GetSingle(), Is.EqualTo(18.5f));
    }

    private HostEnvironment CreateHost() =>
        new(_temp, name => name is "XDG_CACHE_HOME" or "XDG_RUNTIME_DIR" ? _temp : null);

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
                        ui_scale = 1.0,
                        screen_width = 1600,
                        screen_height = 900,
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

        return new
        {
            ok = true,
            path = outputPath,
            screen_width = 1600,
            screen_height = 900,
            ui_scale = 1.0,
            bytes = new FileInfo(outputPath).Length,
        };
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
            window_rect = new { x = (double)cropX, y = (double)cropY, width = (double)cropW, height = (double)cropH },
            ui_scale = 1.0,
            crop_rect = new { x = cropX, y = cropY, width = cropW, height = cropH },
            screen_width = 1600,
            screen_height = 900,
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
            width = size,
            height = size,
        };
    }

    private static object HandleCaptureMap(LinkRpcRequest req)
    {
        var p = req.Params!.Value;
        var outputPath = p.GetProperty("output_path").GetString()!;
        var x = p.TryGetProperty("x", out var xProp) ? xProp.GetInt32() : 100;
        var z = p.TryGetProperty("z", out var zProp) ? zProp.GetInt32() : 100;

        WriteSolidPng(outputPath, 1600, 900, 40, 120, 60, 255);

        return new
        {
            ok = true,
            path = outputPath,
            cell = new { x, z },
            screen_width = 1600,
            screen_height = 900,
        };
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
