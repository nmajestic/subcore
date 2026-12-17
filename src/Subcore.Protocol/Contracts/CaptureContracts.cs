using System.Text.Json;

namespace Subcore.Link;

public sealed record CaptureRectDto(float X, float Y, float Width, float Height);

public sealed record CapturePixelRectDto(int X, int Y, int Width, int Height);

public sealed record CaptureWindowEntryDto(
    int Index,
    string Type,
    string Name,
    CaptureRectDto Rect,
    float UiScale,
    CapturePixelRectDto PixelRect);

public sealed record CaptureWindowsListResponse(
    bool Ok,
    IReadOnlyList<CaptureWindowEntryDto> Windows,
    float UiScale,
    int ScreenWidth,
    int ScreenHeight);

public sealed record CaptureScreenRequest(
    string OutputPath,
    int? WaitFrames = null,
    int? TimeoutMs = null);

public sealed record ParsedCaptureScreenRequest(
    string OutputPath,
    int WaitFrames,
    int TimeoutMs);

public sealed record CaptureScreenResponse(
    bool Ok,
    string Path,
    int ScreenWidth,
    int ScreenHeight,
    float UiScale,
    long Bytes,
    string? CaptureMode = null);

public sealed record CaptureWindowRequest(
    string OutputPath,
    string? Window = null,
    int? TimeoutMs = null);

public sealed record ParsedCaptureWindowRequest(
    string OutputPath,
    string? Window,
    int TimeoutMs);

public sealed record CaptureWindowResponse(
    bool Ok,
    string Path,
    string WindowType,
    CaptureRectDto WindowRect,
    float UiScale,
    CapturePixelRectDto CropRect,
    int ScreenWidth,
    int ScreenHeight,
    long Bytes,
    string? CaptureMode = null);

public sealed record CaptureDefRequest(
    string Def,
    string OutputPath,
    string? Rotation = null,
    bool AllRotations = false,
    int Size = CaptureContracts.DefaultDefSize);

public sealed record ParsedCaptureDefRequest(
    string Def,
    string OutputPath,
    bool AllRotations,
    IReadOnlyList<string> RotationNames,
    int Size);

public sealed record CaptureDefResponse(
    bool Ok,
    string Def,
    string Kind,
    IReadOnlyDictionary<string, string> Paths,
    int Width,
    int Height);

public sealed record CaptureMapRequest(
    string OutputPath,
    int? X = null,
    int? Z = null,
    float? Zoom = null,
    int? TimeoutMs = null);

public sealed record ParsedCaptureMapRequest(
    string OutputPath,
    int? X,
    int? Z,
    float? Zoom,
    int TimeoutMs);

public sealed record CaptureMapResponse(
    bool Ok,
    string Path,
    LinkGridPoint Cell,
    int ScreenWidth,
    int ScreenHeight,
    long Bytes,
    string? CaptureMode = null);

public static class CaptureContracts
{
    public const int DefaultTimeoutMs = 5000;
    public const int MinTimeoutMs = 100;
    public const int DefaultWaitFrames = 1;
    public const int MaxWaitFrames = 10;
    public const int MinDefSize = 32;
    public const int MaxDefSize = 1024;
    public const int DefaultDefSize = 256;

    public static readonly IReadOnlyList<string> AllRotationNames = ["south", "north", "east", "west"];

    public static ParsedCaptureScreenRequest ParseScreen(JsonElement? parameters)
    {
        var outputPath = RequireOutputPath(parameters);
        var waitFrames = Math.Clamp(LinkJsonParams.GetInt(parameters, "wait_frames", DefaultWaitFrames), 0, MaxWaitFrames);
        var timeoutMs = Math.Max(MinTimeoutMs, LinkJsonParams.GetInt(parameters, "timeout_ms", DefaultTimeoutMs));
        return new ParsedCaptureScreenRequest(outputPath, waitFrames, timeoutMs);
    }

    public static ParsedCaptureWindowRequest ParseWindow(JsonElement? parameters)
    {
        var outputPath = RequireOutputPath(parameters);
        var windowQuery = LinkJsonParams.GetString(parameters, "window");
        var timeoutMs = Math.Max(MinTimeoutMs, LinkJsonParams.GetInt(parameters, "timeout_ms", DefaultTimeoutMs));
        return new ParsedCaptureWindowRequest(outputPath, windowQuery, timeoutMs);
    }

    public static ParsedCaptureDefRequest ParseDef(JsonElement? parameters)
    {
        var defName = LinkJsonParams.GetString(parameters, "def");
        if (string.IsNullOrWhiteSpace(defName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'def' is required.");

        var outputPath = RequireOutputPath(parameters);
        var allRotations = LinkJsonParams.GetBool(parameters, "all_rotations", defaultValue: false);
        var rotationArg = LinkJsonParams.GetString(parameters, "rotation");
        var size = Math.Clamp(LinkJsonParams.GetInt(parameters, "size", DefaultDefSize), MinDefSize, MaxDefSize);
        var rotations = ResolveRotationNames(rotationArg, allRotations);

        return new ParsedCaptureDefRequest(defName, outputPath, allRotations, rotations, size);
    }

    public static ParsedCaptureMapRequest ParseMap(JsonElement? parameters)
    {
        var outputPath = RequireOutputPath(parameters);
        var timeoutMs = Math.Max(MinTimeoutMs, LinkJsonParams.GetInt(parameters, "timeout_ms", DefaultTimeoutMs));
        int? x = LinkJsonParams.TryGetInt(parameters, "x", out var parsedX) ? parsedX : null;
        int? z = LinkJsonParams.TryGetInt(parameters, "z", out var parsedZ) ? parsedZ : null;
        var zoom = LinkJsonParams.TryGetOptionalFloat(parameters, "zoom");

        return new ParsedCaptureMapRequest(outputPath, x, z, zoom, timeoutMs);
    }

    public static IReadOnlyList<string> ResolveRotationNames(string? rotationArg, bool allRotations)
    {
        if (allRotations)
            return AllRotationNames;

        var normalized = string.IsNullOrWhiteSpace(rotationArg)
            ? "south"
            : rotationArg.Trim().ToLowerInvariant();

        return normalized switch
        {
            "south" => ["south"],
            "north" => ["north"],
            "east" => ["east"],
            "west" => ["west"],
            _ => throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Invalid rotation '{rotationArg}'. Expected south, north, east, or west."),
        };
    }

    public static string GetRotationOutputPath(string outputPath, string rotName, bool allRotations)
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

    public static CapturePixelRectDto ComputePixelRect(CaptureRectDto rect, float scale) =>
        new(
            X: (int)Math.Round(rect.X * scale, MidpointRounding.AwayFromZero),
            Y: (int)Math.Round(rect.Y * scale, MidpointRounding.AwayFromZero),
            Width: (int)Math.Round(rect.Width * scale, MidpointRounding.AwayFromZero),
            Height: (int)Math.Round(rect.Height * scale, MidpointRounding.AwayFromZero));

    /// <summary>True when every pixel has the same color, which means nothing was drawn.</summary>
    public static bool IsSingleColor(IEnumerable<int> colors)
    {
        int? first = null;
        foreach (var color in colors)
        {
            if (first is { } seen && color != seen)
                return false;
            first ??= color;
        }

        return true;
    }

    private static string RequireOutputPath(JsonElement? parameters)
    {
        var outputPath = LinkJsonParams.GetString(parameters, "output_path");
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'output_path' is required.");

        return outputPath;
    }
}
