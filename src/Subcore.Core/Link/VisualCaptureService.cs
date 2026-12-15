using System.Globalization;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Link;

namespace Subcore.Core.Link;

/// <summary>Metadata and optional base64 payload for a single captured PNG image.</summary>
public sealed record CaptureImageResult(
    string Path,
    int Width,
    int Height,
    long Bytes,
    string? Base64Png = null,
    string? Label = null);

/// <summary>Result of a visual capture operation against a running Subcore Link instance.</summary>
public sealed record VisualCaptureResult(
    bool Ok,
    string Kind,
    IReadOnlyList<CaptureImageResult> Images,
    string Summary,
    JsonElement? RawMetadata = null,
    string? CaptureMode = null);

/// <summary>Metadata describing an open RimWorld window returned by <c>capture.windows</c>.</summary>
public sealed record OpenWindowInfo(
    int Index,
    string Type,
    string Name,
    double X,
    double Y,
    double Width,
    double Height,
    int PixelX,
    int PixelY,
    int PixelWidth,
    int PixelHeight);

/// <summary>
/// Host-side service that orchestrates Link <c>capture.*</c> RPC calls, allocates cache PNG paths,
/// crops/downscales captures via <see cref="PngHelper"/>, and optionally encodes base64 PNG payloads.
/// </summary>
public sealed class VisualCaptureService(HostEnvironment host)
{
    public const int DefaultMaxWidth = 1280;

    private readonly HostEnvironment _host = host ?? throw new ArgumentNullException(nameof(host));
    private long _sequence;

    /// <summary>Directory where host-allocated capture PNGs are stored.</summary>
    public string CacheDirectory => Path.Combine(_host.CacheHome, "subcore", "captures");

    /// <summary>Lists all open windows in the running RimWorld instance.</summary>
    public async Task<IReadOnlyList<OpenWindowInfo>> ListWindowsAsync(
        LinkClient client,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        var raw = await client.CallAsync(LinkMethods.CaptureWindowsList, parameters: null, ct: ct)
            .ConfigureAwait(false);

        if (!raw.TryGetProperty("windows", out var windowsProp) || windowsProp.ValueKind != JsonValueKind.Array)
            return [];

        var windows = new List<OpenWindowInfo>();
        foreach (var item in windowsProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var index = GetInt32(item, "index");
            var type = GetString(item, "type") ?? string.Empty;
            var name = GetString(item, "name") ?? string.Empty;

            double x = 0, y = 0, width = 0, height = 0;
            if (item.TryGetProperty("rect", out var rectProp) && rectProp.ValueKind == JsonValueKind.Object)
            {
                x = GetDouble(rectProp, "x");
                y = GetDouble(rectProp, "y");
                width = GetDouble(rectProp, "width");
                height = GetDouble(rectProp, "height");
            }

            int pixelX = 0, pixelY = 0, pixelWidth = 0, pixelHeight = 0;
            if (item.TryGetProperty("pixel_rect", out var pixelRectProp) && pixelRectProp.ValueKind == JsonValueKind.Object)
            {
                pixelX = GetInt32(pixelRectProp, "x");
                pixelY = GetInt32(pixelRectProp, "y");
                pixelWidth = GetInt32(pixelRectProp, "width");
                pixelHeight = GetInt32(pixelRectProp, "height");
            }

            windows.Add(new OpenWindowInfo(
                index,
                type,
                name,
                x,
                y,
                width,
                height,
                pixelX,
                pixelY,
                pixelWidth,
                pixelHeight));
        }

        return windows;
    }

    /// <summary>Captures the full game screen and optionally downscales it to <paramref name="maxWidth"/>.</summary>
    public async Task<VisualCaptureResult> CaptureScreenAsync(
        LinkClient client,
        string? outputPath = null,
        int maxWidth = DefaultMaxWidth,
        bool includeBase64 = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        var targetPath = ResolveOutputPath(outputPath, "screen");
        var raw = await client.CallAsync(
            LinkMethods.CaptureScreen,
            new { output_path = targetPath },
            ct: ct).ConfigureAwait(false);

        var actualPath = GetString(raw, "path") ?? targetPath;
        var image = ProcessCaptureFile(
            actualPath,
            cropRect: null,
            maxWidth: maxWidth > 0 ? maxWidth : null,
            includeBase64: includeBase64);

        var captureMode = GetString(raw, "capture_mode");
        var modeSuffix = FormatCaptureModeSuffix(captureMode);
        return new VisualCaptureResult(
            Ok: GetBool(raw, "ok", defaultValue: true),
            Kind: "screen",
            Images: [image],
            Summary: $"Captured screen ({image.Width}x{image.Height}, {image.Bytes} bytes){modeSuffix}.",
            RawMetadata: raw,
            CaptureMode: captureMode);
    }

    /// <summary>
    /// Captures a specific open RimWorld window (or the topmost window when <paramref name="window"/> is null),
    /// crops the screenshot to the window's pixel bounds, and optionally downscales it.
    /// </summary>
    public async Task<VisualCaptureResult> CaptureWindowAsync(
        LinkClient client,
        string? window = null,
        string? outputPath = null,
        int maxWidth = DefaultMaxWidth,
        bool includeBase64 = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        var targetPath = ResolveOutputPath(outputPath, "window");
        var raw = await client.CallAsync(
            LinkMethods.CaptureWindow,
            new { output_path = targetPath, window },
            ct: ct).ConfigureAwait(false);

        var actualPath = GetString(raw, "path") ?? targetPath;
        var cropRect = TryParseCropRect(raw);
        var image = ProcessCaptureFile(
            actualPath,
            cropRect: cropRect,
            maxWidth: maxWidth > 0 ? maxWidth : null,
            includeBase64: includeBase64);

        var windowType = GetString(raw, "window_type") ?? window ?? "window";
        var captureMode = GetString(raw, "capture_mode");
        var modeSuffix = FormatCaptureModeSuffix(captureMode);
        return new VisualCaptureResult(
            Ok: GetBool(raw, "ok", defaultValue: true),
            Kind: "window",
            Images: [image],
            Summary: $"Captured window '{windowType}' ({image.Width}x{image.Height}, {image.Bytes} bytes){modeSuffix}.",
            RawMetadata: raw,
            CaptureMode: captureMode);
    }

    /// <summary>Renders a ThingDef or PawnKindDef to PNG for one or all four cardinal rotations.</summary>
    public async Task<VisualCaptureResult> CaptureDefAsync(
        LinkClient client,
        string defName,
        string? rotation = null,
        bool allRotations = false,
        int size = 256,
        string? outputPath = null,
        bool includeBase64 = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(defName);

        var targetPath = ResolveOutputPath(outputPath, $"def-{SanitizeFileSegment(defName)}");
        var raw = await client.CallAsync(
            LinkMethods.CaptureDef,
            new
            {
                def = defName,
                output_path = targetPath,
                rotation,
                all_rotations = allRotations,
                size,
            },
            ct: ct).ConfigureAwait(false);

        if (!raw.TryGetProperty("paths", out var pathsProp) || pathsProp.ValueKind != JsonValueKind.Object)
            throw new SubcoreException($"Link RPC '{LinkMethods.CaptureDef}' returned no image paths for '{defName}'.");

        var images = new List<CaptureImageResult>();
        foreach (var entry in pathsProp.EnumerateObject())
        {
            var imagePath = entry.Value.GetString();
            if (string.IsNullOrWhiteSpace(imagePath))
                continue;

            images.Add(ReadCapturedImage(imagePath, includeBase64, label: entry.Name));
        }

        if (images.Count == 0)
            throw new SubcoreException($"Link RPC '{LinkMethods.CaptureDef}' returned empty image paths for '{defName}'.");

        var defKind = GetString(raw, "kind") ?? "def";
        return new VisualCaptureResult(
            Ok: GetBool(raw, "ok", defaultValue: true),
            Kind: "def",
            Images: images,
            Summary: $"Captured {defKind} def '{defName}' ({images.Count} image(s)).",
            RawMetadata: raw);
    }

    /// <summary>Jumps the map camera if requested, captures the map view, and optionally downscales it.</summary>
    public async Task<VisualCaptureResult> CaptureMapAsync(
        LinkClient client,
        int? x = null,
        int? z = null,
        float? zoom = null,
        string? outputPath = null,
        int maxWidth = DefaultMaxWidth,
        bool includeBase64 = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        var targetPath = ResolveOutputPath(outputPath, "map");
        var raw = await client.CallAsync(
            LinkMethods.CaptureMap,
            new { output_path = targetPath, x, z, zoom },
            ct: ct).ConfigureAwait(false);

        var actualPath = GetString(raw, "path") ?? targetPath;
        var image = ProcessCaptureFile(
            actualPath,
            cropRect: null,
            maxWidth: maxWidth > 0 ? maxWidth : null,
            includeBase64: includeBase64);

        var captureMode = GetString(raw, "capture_mode");
        var modeSuffix = FormatCaptureModeSuffix(captureMode);
        return new VisualCaptureResult(
            Ok: GetBool(raw, "ok", defaultValue: true),
            Kind: "map",
            Images: [image],
            Summary: $"Captured map ({image.Width}x{image.Height}, {image.Bytes} bytes){modeSuffix}.",
            RawMetadata: raw,
            CaptureMode: captureMode);
    }

    /// <summary>Allocates a unique PNG path under <see cref="CacheDirectory"/>.</summary>
    public string AllocateCapturePath(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        Directory.CreateDirectory(CacheDirectory);
        var seq = Interlocked.Increment(ref _sequence);
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var safePrefix = SanitizeFileSegment(prefix);
        return Path.Combine(CacheDirectory, $"{safePrefix}-{timestamp}-{seq:D4}-{Guid.NewGuid():N}.png");
    }

    private string ResolveOutputPath(string? outputPath, string prefix)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return AllocateCapturePath(prefix);

        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        return fullPath;
    }

    private static CaptureImageResult ProcessCaptureFile(
        string path,
        (int X, int Y, int Width, int Height)? cropRect,
        int? maxWidth,
        bool includeBase64,
        string? label = null)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Captured PNG file not found at '{path}'.", path);

        if (cropRect is not null || maxWidth is > 0)
        {
            var (width, height, _, _) = PngHelper.CropAndDownscaleFile(
                path,
                path,
                cropRect,
                maxWidth is > 0 ? maxWidth : null);

            return CreateImageResult(path, width, height, includeBase64, label);
        }

        return ReadCapturedImage(path, includeBase64, label);
    }

    private static CaptureImageResult ReadCapturedImage(
        string path,
        bool includeBase64,
        string? label = null)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Captured PNG file not found at '{path}'.", path);

        var bytes = File.ReadAllBytes(path);
        var decoded = PngHelper.Decode(bytes);
        var base64 = includeBase64 ? Convert.ToBase64String(bytes) : null;
        return new CaptureImageResult(path, decoded.Width, decoded.Height, bytes.Length, base64, label);
    }

    private static CaptureImageResult CreateImageResult(
        string path,
        int width,
        int height,
        bool includeBase64,
        string? label)
    {
        if (includeBase64)
        {
            var bytes = File.ReadAllBytes(path);
            return new CaptureImageResult(path, width, height, bytes.Length, Convert.ToBase64String(bytes), label);
        }

        var fileLength = new FileInfo(path).Length;
        return new CaptureImageResult(path, width, height, fileLength, Base64Png: null, Label: label);
    }

    private static (int X, int Y, int Width, int Height)? TryParseCropRect(JsonElement raw)
    {
        if (!raw.TryGetProperty("crop_rect", out var rect) || rect.ValueKind != JsonValueKind.Object)
            return null;

        if (!TryGetInt32(rect, "x", out var x)
            || !TryGetInt32(rect, "y", out var y)
            || !TryGetInt32(rect, "width", out var width)
            || !TryGetInt32(rect, "height", out var height))
        {
            return null;
        }

        return width > 0 && height > 0 ? (x, y, width, height) : null;
    }

    private static string SanitizeFileSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0 || char.IsWhiteSpace(chars[i]))
                chars[i] = '_';
        }

        var result = new string(chars);
        return string.IsNullOrEmpty(result) ? "capture" : result;
    }

    private static string FormatCaptureModeSuffix(string? captureMode) =>
        !string.IsNullOrWhiteSpace(captureMode)
        && captureMode.StartsWith("offscreen", StringComparison.OrdinalIgnoreCase)
            ? $" [{captureMode}]"
            : string.Empty;

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetBool(JsonElement obj, string name, bool defaultValue) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : defaultValue;

    private static int GetInt32(JsonElement obj, string name) =>
        TryGetInt32(obj, name, out var value) ? value : 0;

    private static bool TryGetInt32(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value);
    }

    private static double GetDouble(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop)
        && prop.ValueKind == JsonValueKind.Number
        && prop.TryGetDouble(out var value)
            ? value
            : 0;
}
