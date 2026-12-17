using System.Globalization;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Link;

namespace Subcore.Core.Link;

public sealed record CaptureImageResult(
    string Path,
    int Width,
    int Height,
    long Bytes,
    string? Base64Png = null,
    string? Label = null);

public sealed record VisualCaptureResult(
    bool Ok,
    string Kind,
    IReadOnlyList<CaptureImageResult> Images,
    string Summary,
    JsonElement? RawMetadata = null,
    string? CaptureMode = null);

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

public sealed class VisualCaptureService(HostEnvironment host)
{
    public const int DefaultMaxWidth = 1280;

    private readonly HostEnvironment _host = host ?? throw new ArgumentNullException(nameof(host));
    private long _sequence;

    public string CacheDirectory => Path.Combine(_host.SubcoreCacheDir, "captures");

    public async Task<IReadOnlyList<OpenWindowInfo>> ListWindowsAsync(
        LinkClient client,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        var raw = await client.CallAsync(LinkMethods.CaptureWindowsList, parameters: null, ct: ct)
            .ConfigureAwait(false);

        var response = raw.ValueKind == JsonValueKind.Object
            ? raw.Deserialize<CaptureWindowsListResponse>(LinkProtocol.JsonOptions)
            : null;
        if (response?.Windows is not { Count: > 0 })
            return [];

        var windows = new List<OpenWindowInfo>(response.Windows.Count);
        foreach (var item in response.Windows)
        {
            var rect = item.Rect;
            var pixelRect = item.PixelRect;
            windows.Add(new OpenWindowInfo(
                item.Index,
                item.Type ?? string.Empty,
                item.Name ?? string.Empty,
                Math.Round(rect?.X ?? 0.0, 3),
                Math.Round(rect?.Y ?? 0.0, 3),
                Math.Round(rect?.Width ?? 0.0, 3),
                Math.Round(rect?.Height ?? 0.0, 3),
                pixelRect?.X ?? 0,
                pixelRect?.Y ?? 0,
                pixelRect?.Width ?? 0,
                pixelRect?.Height ?? 0));
        }

        return windows;
    }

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
            new CaptureScreenRequest(OutputPath: targetPath),
            ct: ct).ConfigureAwait(false);

        var response = raw.Deserialize<CaptureScreenResponse>(LinkProtocol.JsonOptions);
        var actualPath = string.IsNullOrWhiteSpace(response?.Path) ? targetPath : response.Path;
        var image = ProcessCaptureFile(
            actualPath,
            cropRect: null,
            maxWidth: maxWidth > 0 ? maxWidth : null,
            includeBase64: includeBase64);

        var captureMode = response?.CaptureMode;
        var modeSuffix = FormatCaptureModeSuffix(captureMode);
        var ok = raw.TryGetProperty("ok", out _) ? response?.Ok ?? true : true;
        return new VisualCaptureResult(
            Ok: ok,
            Kind: "screen",
            Images: [image],
            Summary: $"Captured screen ({image.Width}x{image.Height}, {image.Bytes} bytes){modeSuffix}.",
            RawMetadata: raw,
            CaptureMode: captureMode);
    }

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
            new CaptureWindowRequest(OutputPath: targetPath, Window: window),
            ct: ct).ConfigureAwait(false);

        var response = raw.Deserialize<CaptureWindowResponse>(LinkProtocol.JsonOptions);
        var actualPath = string.IsNullOrWhiteSpace(response?.Path) ? targetPath : response.Path;
        var cropRect = response?.CropRect is { Width: > 0, Height: > 0 } c
            ? (c.X, c.Y, c.Width, c.Height)
            : ((int X, int Y, int Width, int Height)?)null;
        var image = ProcessCaptureFile(
            actualPath,
            cropRect: cropRect,
            maxWidth: maxWidth > 0 ? maxWidth : null,
            includeBase64: includeBase64);

        var windowType = string.IsNullOrWhiteSpace(response?.WindowType) ? window ?? "window" : response.WindowType;
        var captureMode = response?.CaptureMode;
        var modeSuffix = FormatCaptureModeSuffix(captureMode);
        var ok = raw.TryGetProperty("ok", out _) ? response?.Ok ?? true : true;
        return new VisualCaptureResult(
            Ok: ok,
            Kind: "window",
            Images: [image],
            Summary: $"Captured window '{windowType}' ({image.Width}x{image.Height}, {image.Bytes} bytes){modeSuffix}.",
            RawMetadata: raw,
            CaptureMode: captureMode);
    }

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
            new CaptureDefRequest(
                Def: defName,
                OutputPath: targetPath,
                Rotation: rotation,
                AllRotations: allRotations,
                Size: size),
            ct: ct).ConfigureAwait(false);

        var response = raw.Deserialize<CaptureDefResponse>(LinkProtocol.JsonOptions);
        if (response?.Paths is null)
            throw new SubcoreException($"Link RPC '{LinkMethods.CaptureDef}' returned no image paths for '{defName}'.");

        var images = new List<CaptureImageResult>();
        foreach (var (label, imagePath) in response.Paths)
        {
            if (string.IsNullOrWhiteSpace(imagePath))
                continue;

            images.Add(ReadCapturedImage(imagePath, includeBase64, label: label));
        }

        if (images.Count == 0)
            throw new SubcoreException($"Link RPC '{LinkMethods.CaptureDef}' returned empty image paths for '{defName}'.");

        var defKind = string.IsNullOrWhiteSpace(response.Kind) ? "def" : response.Kind;
        var ok = raw.TryGetProperty("ok", out _) ? response.Ok : true;
        return new VisualCaptureResult(
            Ok: ok,
            Kind: "def",
            Images: images,
            Summary: $"Captured {defKind} def '{defName}' ({images.Count} image(s)).",
            RawMetadata: raw);
    }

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
            new CaptureMapRequest(OutputPath: targetPath, X: x, Z: z, Zoom: zoom),
            ct: ct).ConfigureAwait(false);

        var response = raw.Deserialize<CaptureMapResponse>(LinkProtocol.JsonOptions);
        var actualPath = string.IsNullOrWhiteSpace(response?.Path) ? targetPath : response.Path;
        var image = ProcessCaptureFile(
            actualPath,
            cropRect: null,
            maxWidth: maxWidth > 0 ? maxWidth : null,
            includeBase64: includeBase64);

        var captureMode = response?.CaptureMode;
        var modeSuffix = FormatCaptureModeSuffix(captureMode);
        var ok = raw.TryGetProperty("ok", out _) ? response?.Ok ?? true : true;
        return new VisualCaptureResult(
            Ok: ok,
            Kind: "map",
            Images: [image],
            Summary: $"Captured map ({image.Width}x{image.Height}, {image.Bytes} bytes){modeSuffix}.",
            RawMetadata: raw,
            CaptureMode: captureMode);
    }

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
            ? " [offscreen, without the interface]"
            : string.Empty;
}
