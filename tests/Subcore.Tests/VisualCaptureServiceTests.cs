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
                    LinkMethods.CaptureWindowsList => new CaptureWindowsListResponse(
                        Ok: true,
                        Windows:
                        [
                            new CaptureWindowEntryDto(
                                Index: 0,
                                Type: "RimWorld.MainTabWindow_Inspect",
                                Name: "MainTabWindow_Inspect",
                                Rect: new CaptureRectDto(0f, 500f, 432f, 200f),
                                UiScale: 2.0f,
                                PixelRect: CaptureContracts.ComputePixelRect(new CaptureRectDto(0f, 500f, 432f, 200f), 2.0f)),
                            new CaptureWindowEntryDto(
                                Index: 1,
                                Type: "RimWorld.Dialog_ModSettings",
                                Name: "Dialog_ModSettings",
                                Rect: new CaptureRectDto(100f, 50f, 1400f, 700f),
                                UiScale: 1.0f,
                                PixelRect: CaptureContracts.ComputePixelRect(new CaptureRectDto(100f, 50f, 1400f, 700f), 1.0f)),
                        ],
                        UiScale: 1.0f,
                        ScreenWidth: 1600,
                        ScreenHeight: 900),
                    LinkMethods.CaptureScreen => HandleCaptureScreen(req),
                    LinkMethods.CaptureWindow => HandleCaptureWindow(req),
                    LinkMethods.CaptureDef => HandleCaptureDef(req),
                    LinkMethods.CaptureMap => HandleCaptureMap(req),
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };
                return Task.FromResult<object?>(result);
            });

    private static CaptureScreenResponse HandleCaptureScreen(LinkRpcRequest req)
    {
        var parsed = CaptureContracts.ParseScreen(req.Params);
        WriteSolidPng(parsed.OutputPath, 1600, 900, 30, 60, 180, 255);

        return new CaptureScreenResponse(
            Ok: true,
            Path: parsed.OutputPath,
            ScreenWidth: 1600,
            ScreenHeight: 900,
            UiScale: 1.0f,
            Bytes: new FileInfo(parsed.OutputPath).Length);
    }

    private static CaptureWindowResponse HandleCaptureWindow(LinkRpcRequest req)
    {
        var parsed = CaptureContracts.ParseWindow(req.Params);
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

        PngHelper.EncodeFile(new PngImage(1600, 900, pixels), parsed.OutputPath);

        var rect = new CaptureRectDto(cropX, cropY, cropW, cropH);
        return new CaptureWindowResponse(
            Ok: true,
            Path: parsed.OutputPath,
            WindowType: "RimWorld.Dialog_ModSettings",
            WindowRect: rect,
            UiScale: 1.0f,
            CropRect: CaptureContracts.ComputePixelRect(rect, 1.0f),
            ScreenWidth: 1600,
            ScreenHeight: 900,
            Bytes: new FileInfo(parsed.OutputPath).Length);
    }

    private static CaptureDefResponse HandleCaptureDef(LinkRpcRequest req)
    {
        var parsed = CaptureContracts.ParseDef(req.Params);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var rot in parsed.RotationNames)
        {
            var target = CaptureContracts.GetRotationOutputPath(parsed.OutputPath, rot, parsed.AllRotations);
            WriteSolidPng(target, parsed.Size, parsed.Size, 120, 140, 160, 255);
            paths[rot] = target;
        }

        return new CaptureDefResponse(
            Ok: true,
            Def: parsed.Def,
            Kind: "thing",
            Paths: paths,
            Width: parsed.Size,
            Height: parsed.Size);
    }

    private static CaptureMapResponse HandleCaptureMap(LinkRpcRequest req)
    {
        var parsed = CaptureContracts.ParseMap(req.Params);
        var x = parsed.X ?? 100;
        var z = parsed.Z ?? 100;

        WriteSolidPng(parsed.OutputPath, 1600, 900, 40, 120, 60, 255);

        return new CaptureMapResponse(
            Ok: true,
            Path: parsed.OutputPath,
            Cell: new LinkGridPoint(x, z),
            ScreenWidth: 1600,
            ScreenHeight: 900,
            Bytes: new FileInfo(parsed.OutputPath).Length);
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
