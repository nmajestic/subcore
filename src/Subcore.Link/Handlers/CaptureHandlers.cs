using System.Diagnostics;
using System.Text.Json;
using RimWorld;
using UnityEngine;
using UnityEngine.Rendering;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>Auto-discovered Link command module for in-engine visual capture handlers.</summary>
internal sealed class CaptureCommandModule : ILinkCommandModule
{
    private const int DefaultTimeoutMs = 5000;
    private const int MinTimeoutMs = 100;
    private const int MinDefSize = 32;
    private const int MaxDefSize = 1024;
    private const int DefaultDefSize = 256;
    private const int DefaultOffscreenWidth = 1280;
    private const int DefaultOffscreenHeight = 720;
    private const int MinOffscreenDimension = 64;
    private const int MaxOffscreenDimension = 4096;

    private static readonly (Rot4 Rot, string Name)[] AllRotations =
    [
        (Rot4.South, "south"),
        (Rot4.North, "north"),
        (Rot4.East, "east"),
        (Rot4.West, "west"),
    ];

    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register(LinkMethods.CaptureWindowsList, HandleCaptureWindows, requiresPlaying: false);
        registry.RegisterMultiTick(LinkMethods.CaptureScreen, CreateCaptureScreenOperation, requiresPlaying: false);
        registry.RegisterMultiTick(LinkMethods.CaptureWindow, CreateCaptureWindowOperation, requiresPlaying: false);
        registry.Register(LinkMethods.CaptureDef, HandleCaptureDef, requiresPlaying: false);
        registry.RegisterMultiTick(LinkMethods.CaptureMap, CreateCaptureMapOperation, requiresPlaying: true);
    }

    private static object HandleCaptureWindows(LinkCommandContext ctx)
    {
        var scale = Prefs.UIScale;
        var openWindows = Find.WindowStack?.Windows;
        var windows = new List<object>();

        if (openWindows is not null)
        {
            for (var i = 0; i < openWindows.Count; i++)
            {
                var window = openWindows[i];
                var type = window.GetType();
                var rect = window.windowRect;

                windows.Add(new
                {
                    index = i,
                    type = type.FullName ?? type.Name,
                    name = type.Name,
                    rect = ToRectDto(rect),
                    ui_scale = scale,
                    pixel_rect = ComputePixelRect(rect, scale),
                });
            }
        }

        return new
        {
            ok = true,
            windows,
            ui_scale = scale,
            screen_width = Screen.width,
            screen_height = Screen.height,
        };
    }

    private static ILinkMultiTickOperation CreateCaptureScreenOperation(LinkCommandContext ctx)
    {
        var outputPath = RequireOutputPath(ctx);
        var waitFrames = Math.Clamp(ctx.GetInt("wait_frames", 1), 0, 10);
        var timeoutMs = Math.Max(MinTimeoutMs, ctx.GetInt("timeout_ms", DefaultTimeoutMs));

        PrepareOutputFile(outputPath);

        return new ScreenshotCaptureOperation(
            outputPath,
            waitFrames,
            timeoutMs,
            onCapture: null,
            buildResult: captured => new
            {
                ok = true,
                path = outputPath,
                screen_width = captured.Width,
                screen_height = captured.Height,
                ui_scale = Prefs.UIScale,
                bytes = captured.Bytes,
                capture_mode = captured.CaptureMode,
            });
    }

    private static ILinkMultiTickOperation CreateCaptureWindowOperation(LinkCommandContext ctx)
    {
        var outputPath = RequireOutputPath(ctx);
        var windowQuery = ctx.GetString("window");
        var timeoutMs = Math.Max(MinTimeoutMs, ctx.GetInt("timeout_ms", DefaultTimeoutMs));

        var targetWindow = FindTargetWindow(windowQuery);
        PrepareOutputFile(outputPath);

        var capturedWindowType = targetWindow.GetType().FullName ?? targetWindow.GetType().Name;
        var capturedRect = targetWindow.windowRect;
        var capturedScale = Prefs.UIScale;

        return new ScreenshotCaptureOperation(
            outputPath,
            waitFrames: 1,
            timeoutMs,
            onCapture: () =>
            {
                var currentWindow = FindTargetWindowOrNull(windowQuery, targetWindow);
                if (currentWindow is not null)
                {
                    capturedWindowType = currentWindow.GetType().FullName ?? currentWindow.GetType().Name;
                    capturedRect = currentWindow.windowRect;
                }

                capturedScale = Prefs.UIScale;
            },
            buildResult: captured => new
            {
                ok = true,
                path = outputPath,
                window_type = capturedWindowType,
                window_rect = ToRectDto(capturedRect),
                ui_scale = capturedScale,
                crop_rect = ComputePixelRect(capturedRect, capturedScale),
                screen_width = captured.Width,
                screen_height = captured.Height,
                bytes = captured.Bytes,
                capture_mode = captured.CaptureMode,
            });
    }

    private static object HandleCaptureDef(LinkCommandContext ctx)
    {
        var defName = ctx.GetString("def");
        if (string.IsNullOrWhiteSpace(defName))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'def' is required.");

        var outputPath = RequireOutputPath(ctx);
        var allRotations = ctx.GetBool("all_rotations", false);
        var rotationArg = ctx.GetString("rotation");
        var size = Math.Clamp(ctx.GetInt("size", DefaultDefSize), MinDefSize, MaxDefSize);
        var rotations = ResolveRotations(rotationArg, allRotations);

        var pawnKind = DefDatabase<PawnKindDef>.GetNamedSilentFail(defName);
        var thingDef = DefDatabase<ThingDef>.GetNamedSilentFail(defName);

        if (pawnKind is null && thingDef?.race is not null)
            pawnKind = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.race == thingDef);

        if (pawnKind is not null)
            return CapturePawnDef(defName, pawnKind, outputPath, rotations, allRotations, size);

        if (thingDef is not null)
            return CaptureThingDef(defName, thingDef, outputPath, rotations, allRotations, size);

        throw new LinkCommandException(
            LinkErrorCodes.InvalidParams,
            $"No ThingDef or PawnKindDef found with defName '{defName}'.");
    }

    private static ILinkMultiTickOperation CreateCaptureMapOperation(LinkCommandContext ctx)
    {
        var outputPath = RequireOutputPath(ctx);
        var timeoutMs = Math.Max(MinTimeoutMs, ctx.GetInt("timeout_ms", DefaultTimeoutMs));

        var map = Find.CurrentMap
            ?? throw new LinkCommandException(LinkErrorCodes.NotPlaying, "No active map (Find.CurrentMap is null).");
        var cameraDriver = Find.CameraDriver
            ?? throw new LinkCommandException(LinkErrorCodes.NotAvailable, "CameraDriver is not available.");

        var x = ctx.GetInt("x", map.Center.x);
        var z = ctx.GetInt("z", map.Center.z);
        var zoom = TryGetOptionalFloat(ctx, "zoom");

        var targetCell = new IntVec3(x, 0, z);
        cameraDriver.JumpToCurrentMapLoc(targetCell);
        if (zoom is float zoomSize && zoomSize > 0f)
            cameraDriver.SetRootPosAndSize(targetCell.ToVector3Shifted(), zoomSize);

        PrepareOutputFile(outputPath);

        return new ScreenshotCaptureOperation(
            outputPath,
            waitFrames: 2,
            timeoutMs,
            onCapture: null,
            buildResult: captured => new
            {
                ok = true,
                path = outputPath,
                cell = new { x, z },
                screen_width = captured.Width,
                screen_height = captured.Height,
                bytes = captured.Bytes,
                capture_mode = captured.CaptureMode,
            });
    }

    private static object CaptureThingDef(
        string defName,
        ThingDef thingDef,
        string outputPath,
        IReadOnlyList<(Rot4 Rot, string Name)> rotations,
        bool allRotations,
        int size)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (rot, rotName) in rotations)
        {
            var texture = thingDef.graphic?.MatAt(rot)?.mainTexture
                ?? thingDef.graphic?.MatSingle?.mainTexture
                ?? thingDef.uiIcon;

            if (texture is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.NotAvailable,
                    $"ThingDef '{defName}' has no renderable texture or uiIcon.");
            }

            var targetPath = GetRotationOutputPath(outputPath, rotName, allRotations);
            RenderTextureToPng(texture, size, size, targetPath);
            paths[rotName] = targetPath;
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

    private static object CapturePawnDef(
        string defName,
        PawnKindDef pawnKind,
        string outputPath,
        IReadOnlyList<(Rot4 Rot, string Name)> rotations,
        bool allRotations,
        int size)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        Pawn? pawn = null;

        try
        {
            pawn = PawnGenerator.GeneratePawn(pawnKind);
            var portraitSize = new Vector2(size, size);

            foreach (var (rot, rotName) in rotations)
            {
                var portraitRt = PortraitsCache.Get(pawn, portraitSize, rot);
                if (portraitRt is null)
                {
                    throw new LinkCommandException(
                        LinkErrorCodes.NotAvailable,
                        $"PortraitsCache returned null for PawnKindDef '{defName}' ({rotName}).");
                }

                var targetPath = GetRotationOutputPath(outputPath, rotName, allRotations);
                RenderTextureToPng(portraitRt, size, size, targetPath);
                paths[rotName] = targetPath;
            }
        }
        finally
        {
            if (pawn is not null && !pawn.Destroyed)
                pawn.Destroy();
        }

        return new
        {
            ok = true,
            def = defName,
            kind = "pawn",
            paths,
            width = size,
            height = size,
        };
    }

    private static void RenderTextureToPng(Texture source, int width, int height, string outputPath)
    {
        var prevActive = RenderTexture.active;
        RenderTexture? rt = null;
        Texture2D? tex2d = null;

        try
        {
            rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(source, rt);

            RenderTexture.active = rt;
            tex2d = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false);
            tex2d.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex2d.Apply();

            var pngBytes = ImageConversion.EncodeToPNG(tex2d);
            if (pngBytes is null || pngBytes.Length == 0)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InternalError,
                    $"ImageConversion.EncodeToPNG returned empty data for '{outputPath}'.");
            }

            WriteBytesAtomically(outputPath, pngBytes);
        }
        finally
        {
            RenderTexture.active = prevActive;

            if (rt is not null)
                RenderTexture.ReleaseTemporary(rt);

            if (tex2d is not null)
                UnityEngine.Object.Destroy(tex2d);
        }
    }

    private static void WriteBytesAtomically(string outputPath, byte[] bytes)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(
            dir ?? ".",
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }

            throw;
        }
    }

    private static Window FindTargetWindow(string? windowQuery)
    {
        var openWindows = Find.WindowStack?.Windows;
        if (openWindows is null || openWindows.Count == 0)
        {
            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                "No open windows in Find.WindowStack.");
        }

        if (string.IsNullOrWhiteSpace(windowQuery))
            return openWindows[^1];

        for (var i = openWindows.Count - 1; i >= 0; i--)
        {
            var w = openWindows[i];
            var type = w.GetType();
            if (type.Name.Contains(windowQuery, StringComparison.OrdinalIgnoreCase)
                || (type.FullName?.Contains(windowQuery, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return w;
            }
        }

        var openTypes = openWindows.Select(w => w.GetType().FullName ?? w.GetType().Name);
        throw new LinkCommandException(
            LinkErrorCodes.InvalidParams,
            $"No open window matching '{windowQuery}'. Open windows: [{string.Join(", ", openTypes)}]");
    }

    private static Window? FindTargetWindowOrNull(string? windowQuery, Window fallback)
    {
        var openWindows = Find.WindowStack?.Windows;
        if (openWindows is null || openWindows.Count == 0)
            return null;

        if (openWindows.Contains(fallback))
            return fallback;

        if (string.IsNullOrWhiteSpace(windowQuery))
            return openWindows[^1];

        for (var i = openWindows.Count - 1; i >= 0; i--)
        {
            var w = openWindows[i];
            var type = w.GetType();
            if (type.Name.Contains(windowQuery, StringComparison.OrdinalIgnoreCase)
                || (type.FullName?.Contains(windowQuery, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return w;
            }
        }

        return null;
    }

    private static IReadOnlyList<(Rot4 Rot, string Name)> ResolveRotations(string? rotationArg, bool allRotations)
    {
        if (allRotations)
            return AllRotations;

        var normalized = string.IsNullOrWhiteSpace(rotationArg)
            ? "south"
            : rotationArg.Trim().ToLowerInvariant();

        return normalized switch
        {
            "south" => [(Rot4.South, "south")],
            "north" => [(Rot4.North, "north")],
            "east" => [(Rot4.East, "east")],
            "west" => [(Rot4.West, "west")],
            _ => throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                $"Invalid rotation '{rotationArg}'. Expected south, north, east, or west."),
        };
    }

    private static string GetRotationOutputPath(string outputPath, string rotName, bool allRotations)
    {
        if (!allRotations)
            return outputPath;

        var dir = Path.GetDirectoryName(outputPath);
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var ext = Path.GetExtension(outputPath);
        if (string.IsNullOrEmpty(ext))
            ext = ".png";

        var fileName = $"{stem}_{rotName}{ext}";
        return string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
    }

    private static string RequireOutputPath(LinkCommandContext ctx)
    {
        var outputPath = ctx.GetString("output_path");
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'output_path' is required.");

        return outputPath;
    }

    private static void PrepareOutputFile(string outputPath)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(fullPath))
            File.Delete(fullPath);
    }

    private static float? TryGetOptionalFloat(LinkCommandContext ctx, string name)
    {
        if (ctx.Params is not { ValueKind: JsonValueKind.Object } obj)
            return null;

        if (obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetSingle(out var value))
        {
            return value;
        }

        return null;
    }

    private static object ToRectDto(Rect rect) => new
    {
        x = rect.x,
        y = rect.y,
        width = rect.width,
        height = rect.height,
    };

    private static object ComputePixelRect(Rect rect, float scale) => new
    {
        x = (int)Math.Round(rect.x * scale, MidpointRounding.AwayFromZero),
        y = (int)Math.Round(rect.y * scale, MidpointRounding.AwayFromZero),
        width = (int)Math.Round(rect.width * scale, MidpointRounding.AwayFromZero),
        height = (int)Math.Round(rect.height * scale, MidpointRounding.AwayFromZero),
    };

    private readonly record struct ScreenshotCaptureResult(long Bytes, int Width, int Height, string CaptureMode);

    private static bool IsNullGraphicsDevice()
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            return true;

        return HasAnyCommandLineArg("-Headless", "-nographics");
    }

    private static bool IsHeadlessOrNoWindow()
    {
        if (Application.isBatchMode)
            return true;

        if (Screen.windowWidth <= 0 || Screen.windowHeight <= 0)
            return true;

        return HasAnyCommandLineArg("-NoWindow", "-batchmode");
    }

    private static bool HasAnyCommandLineArg(params string[] flags)
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            for (var j = 0; j < flags.Length; j++)
            {
                if (string.Equals(arg, flags[j], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static Camera? ResolveActiveCamera()
    {
        if (Camera.main is { } main && main.isActiveAndEnabled)
            return main;

        if (Find.Camera is { } gameCamera && gameCamera.isActiveAndEnabled)
            return gameCamera;

        var cameras = Camera.allCameras;
        if (cameras is not null)
        {
            Camera? best = null;
            for (var i = 0; i < cameras.Length; i++)
            {
                var candidate = cameras[i];
                if (candidate is null || !candidate.isActiveAndEnabled)
                    continue;

                if (best is null || candidate.depth > best.depth)
                    best = candidate;
            }

            if (best is not null)
                return best;
        }

        return Camera.main ?? Find.Camera;
    }

    private static bool TryCaptureOffscreenCamera(
        string outputPath,
        string captureMode,
        out ScreenshotCaptureResult capture,
        out string failureReason)
    {
        capture = default;
        failureReason = string.Empty;

        var camera = ResolveActiveCamera();
        if (camera is null)
        {
            failureReason =
                "Headless/no-window capture unavailable: no active camera (Camera.main is null) and no swapchain framebuffer is present. "
                + "Launch with --window virtual (Xvfb) or --window visible for full screen/UI capture, or use 'subcore link ui-tree' to inspect UI layout.";
            return false;
        }

        var width = Screen.width > 0
            ? Screen.width
            : (camera.pixelWidth > 0 ? camera.pixelWidth : DefaultOffscreenWidth);
        var height = Screen.height > 0
            ? Screen.height
            : (camera.pixelHeight > 0 ? camera.pixelHeight : DefaultOffscreenHeight);
        width = Math.Clamp(width, MinOffscreenDimension, MaxOffscreenDimension);
        height = Math.Clamp(height, MinOffscreenDimension, MaxOffscreenDimension);

        var prevTarget = camera.targetTexture;
        var prevActive = RenderTexture.active;
        RenderTexture? rt = null;
        Texture2D? tex2d = null;

        try
        {
            rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = rt;
            camera.Render();

            RenderTexture.active = rt;
            tex2d = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false);
            tex2d.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex2d.Apply();

            var pngBytes = ImageConversion.EncodeToPNG(tex2d);
            if (pngBytes is null || pngBytes.Length == 0)
            {
                failureReason =
                    "Offscreen RenderTexture camera fallback produced empty PNG data. "
                    + "Launch with --window virtual (Xvfb) or --window visible for full capture, or use 'subcore link ui-tree' to inspect UI layout.";
                return false;
            }

            WriteBytesAtomically(outputPath, pngBytes);
            capture = new ScreenshotCaptureResult(pngBytes.Length, width, height, captureMode);
            return true;
        }
        catch (Exception ex)
        {
            failureReason =
                $"Offscreen RenderTexture camera fallback failed ({ex.GetType().Name}: {ex.Message}). "
                + "Launch with --window virtual (Xvfb) or --window visible for full capture, or use 'subcore link ui-tree' to inspect UI layout.";
            return false;
        }
        finally
        {
            camera.targetTexture = prevTarget;
            RenderTexture.active = prevActive;

            if (rt is not null)
                RenderTexture.ReleaseTemporary(rt);

            if (tex2d is not null)
                UnityEngine.Object.Destroy(tex2d);
        }
    }

    private sealed class ScreenshotCaptureOperation(
        string outputPath,
        int waitFrames,
        int timeoutMs,
        Action? onCapture,
        Func<ScreenshotCaptureResult, object?> buildResult) : ILinkMultiTickOperation
    {
        private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        private static readonly byte[] PngIendTrailer = [0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];

        private int _remainingWaitFrames = waitFrames;
        private bool _captureTriggered;
        private bool _fallbackAttempted;
        private string? _fallbackFailure;
        private Stopwatch? _writeTimer;

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            result = null;

            if (!_captureTriggered)
            {
                if (_remainingWaitFrames > 0)
                {
                    _remainingWaitFrames--;
                    return false;
                }

                onCapture?.Invoke();

                if (IsNullGraphicsDevice())
                {
                    throw new LinkCommandException(
                        LinkErrorCodes.NotAvailable,
                        "Cannot capture screenshot: running without a graphics device (-Headless/-nographics). "
                        + "Launch with --window virtual (Xvfb) or --window visible for PNG capture, or use 'subcore link ui-tree' to inspect UI layout.");
                }

                if (IsHeadlessOrNoWindow())
                {
                    if (TryCaptureOffscreenCamera(outputPath, "offscreen_camera", out var offscreen, out var reason))
                    {
                        result = buildResult(offscreen);
                        return true;
                    }

                    throw new LinkCommandException(LinkErrorCodes.NotAvailable, reason);
                }

                ScreenCapture.CaptureScreenshot(outputPath);
                _captureTriggered = true;
                _writeTimer = Stopwatch.StartNew();
                return false;
            }

            if (TryGetCompletePngSize(outputPath, out var bytes))
            {
                result = buildResult(new ScreenshotCaptureResult(bytes, Screen.width, Screen.height, "swapchain"));
                return true;
            }

            var elapsedMs = _writeTimer?.ElapsedMilliseconds ?? 0;
            var fallbackAfterMs = Math.Min(timeoutMs / 2, 1500);
            if (!_fallbackAttempted && elapsedMs >= fallbackAfterMs)
            {
                _fallbackAttempted = true;
                if (TryCaptureOffscreenCamera(outputPath, "offscreen_fallback", out var fallback, out var reason))
                {
                    result = buildResult(fallback);
                    return true;
                }

                _fallbackFailure = reason;
            }

            if (elapsedMs >= timeoutMs)
            {
                var detail = string.IsNullOrWhiteSpace(_fallbackFailure)
                    ? "Launch with --window virtual (Xvfb) or --window visible for swapchain capture."
                    : $"Offscreen fallback also failed: {_fallbackFailure}";
                throw new LinkCommandException(
                    LinkErrorCodes.Timeout,
                    $"Timed out after {timeoutMs} ms waiting for screenshot file '{outputPath}'. {detail}");
            }

            return false;
        }

        private static bool TryGetCompletePngSize(string path, out long bytes)
        {
            bytes = 0;

            try
            {
                if (!File.Exists(path))
                    return false;

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length < 33)
                    return false;

                Span<byte> header = stackalloc byte[8];
                if (fs.Read(header) != 8 || !header.SequenceEqual(PngSignature))
                    return false;

                fs.Seek(-8, SeekOrigin.End);
                Span<byte> trailer = stackalloc byte[8];
                if (fs.Read(trailer) != 8 || !trailer.SequenceEqual(PngIendTrailer))
                    return false;

                bytes = fs.Length;
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
