using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Link;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class CaptureTool(HostEnvironment host)
{
    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "windows", "screen", "window", "def", "map",
    };

    [McpServerTool(Name = "subcore_capture", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Capture RimWorld screen, window, def, or map PNG.")]
    public async Task<IReadOnlyList<ContentBlock>> Capture(
        [Description("windows|screen|window|def|map")] string action,
        [Description("def: ThingDef/PawnKindDef (req); window: type/title.")] string? target = null,
        string? profile = null,
        string? socket = null,
        [Description("def: north|south|east|west (def: south).")] string? rotation = null,
        bool all_rotations = false,
        int size = 256,
        int? x = null,
        int? z = null,
        [Description("map: camera root size (smaller zooms in).")] float? zoom = null,
        [Description("screen/window/map: max px (0 off).")] int max_width = 1280,
        [Description(".png under projects_dir or cache (def: auto).")] string? out_path = null,
        [Description("Return inline PNG blocks.")] bool inline = false,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return
            [
                new TextContentBlock
                {
                    Text = McpErrors.Fail(
                        normalized.Length == 0 ? "capture" : normalized,
                        $"Unknown action '{action}'. Expected: windows, screen, window, def, map.",
                        "live"),
                },
            ];
        }

        try
        {
            if (normalized == "def" && string.IsNullOrWhiteSpace(target))
            {
                return [new TextContentBlock { Text = McpErrors.Fail("def", "target (defName) is required for action 'def'.", "live") }];
            }

            var service = new VisualCaptureService(host);
            string? resolvedOutPath = null;
            if (normalized != "windows" && !string.IsNullOrWhiteSpace(out_path))
            {
                var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                var paths = new PathResolver(host, config, new PathOverrides());
                resolvedOutPath = ValidateOutPath(
                    out_path,
                    host,
                    paths,
                    service.CacheDirectory,
                    validateAllRotations: normalized == "def" && all_rotations);
            }

            await using var client = await LinkReadTool.ConnectAsync(host, profile, socket, ct: cancellationToken);

            if (normalized == "windows")
            {
                var windows = await service.ListWindowsAsync(client, cancellationToken);
                var json = McpJson.Serialize(new
                {
                    Ok = true,
                    Action = "windows",
                    Windows = windows,
                });
                return [new TextContentBlock { Text = json }];
            }

            var result = normalized switch
            {
                "screen" => await service.CaptureScreenAsync(client, resolvedOutPath, max_width, inline, cancellationToken),
                "window" => await service.CaptureWindowAsync(client, string.IsNullOrWhiteSpace(target) ? null : target.Trim(), resolvedOutPath, max_width, inline, cancellationToken),
                "def" => await service.CaptureDefAsync(client, target!.Trim(), rotation, all_rotations, size, resolvedOutPath, inline, cancellationToken),
                "map" => await service.CaptureMapAsync(client, x, z, zoom, resolvedOutPath, max_width, inline, cancellationToken),
                _ => throw new InvalidOperationException(),
            };

            var metadataJson = McpJson.Serialize(new
            {
                result.Ok,
                Action = normalized,
                result.Kind,
                result.Summary,
                result.CaptureMode,
                Images = result.Images.Select(i => new
                {
                    i.Path,
                    i.Width,
                    i.Height,
                    i.Bytes,
                    i.Label,
                }),
            });

            var blocks = new List<ContentBlock>
            {
                new TextContentBlock { Text = metadataJson },
            };

            if (inline)
            {
                foreach (var img in result.Images)
                {
                    if (!string.IsNullOrEmpty(img.Base64Png))
                    {
                        blocks.Add(new ImageContentBlock
                        {
                            Data = Encoding.UTF8.GetBytes(img.Base64Png),
                            MimeType = "image/png",
                        });
                    }
                }
            }

            return blocks;
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return [new TextContentBlock { Text = McpErrors.Fail(normalized, e.Message, "live") }];
        }
    }

    public static string ValidateOutPath(
        string outPath,
        HostEnvironment host,
        PathResolver paths,
        string captureCacheDir,
        bool validateAllRotations = false)
    {
        var trimmed = outPath.Trim();
        if (!HasValidPngFileName(trimmed))
            throw new SubcoreException($"out_path must be a .png file path: '{trimmed}'.");

        var expanded = ExpandHome(trimmed, host);
        var canonicalPath = ProjectsBoundary.Canonicalize(expanded);

        if (!HasValidPngFileName(canonicalPath) || Directory.Exists(canonicalPath))
            throw new SubcoreException($"out_path must resolve to a .png file path: '{canonicalPath}'.");

        RequireAllowedCapturePath(canonicalPath, host, paths, captureCacheDir);

        if (validateAllRotations)
        {
            var dir = Path.GetDirectoryName(canonicalPath) ?? string.Empty;
            var stem = Path.GetFileNameWithoutExtension(canonicalPath);
            var ext = Path.GetExtension(canonicalPath);
            foreach (var rot in new[] { "south", "north", "east", "west" })
            {
                var rotRaw = Path.Combine(dir, $"{stem}_{rot}{ext}");
                var rotCanonical = ProjectsBoundary.Canonicalize(rotRaw);
                if (!HasValidPngFileName(rotCanonical) || Directory.Exists(rotCanonical))
                    throw new SubcoreException($"out_path rotation target must resolve to a .png file path: '{rotCanonical}'.");

                RequireAllowedCapturePath(rotCanonical, host, paths, captureCacheDir);
            }
        }

        return canonicalPath;
    }

    private static void RequireAllowedCapturePath(
        string canonicalPath,
        HostEnvironment host,
        PathResolver paths,
        string captureCacheDir)
    {
        if (ProjectsBoundary.IsInsideRoot(canonicalPath, captureCacheDir))
            return;

        var allowOutside = string.Equals(
            host.Variable("SUBCORE_ALLOW_OUTSIDE_PROJECTS")
                ?? Environment.GetEnvironmentVariable("SUBCORE_ALLOW_OUTSIDE_PROJECTS"),
            "1",
            StringComparison.Ordinal);
        if (allowOutside)
            return;

        var allowedRoots = new List<string> { captureCacheDir };
        var hasProjectsDir = false;
        try
        {
            allowedRoots.Insert(0, paths.ProjectsDir().Path);
            hasProjectsDir = true;
        }
        catch (SubcoreException)
        {
        }

        if (hasProjectsDir)
        {
            try
            {
                ProjectsBoundary.RequireInsideProjectsRoot(
                    canonicalPath,
                    paths,
                    "capture",
                    ignoreProjects: null,
                    host: host);
                return;
            }
            catch (SubcoreException)
            {
            }
        }

        throw new SubcoreException(
            $"Refusing capture out_path outside allowed roots ({string.Join(", ", allowedRoots)}): '{canonicalPath}'. Save under your configured projects folder or Subcore capture cache, or run via the CLI directly.");
    }

    private static string ExpandHome(string trimmed, HostEnvironment host) =>
        trimmed == "~"
            ? host.Home
            : trimmed.StartsWith("~/", StringComparison.Ordinal)
                || (host.IsWindows && trimmed.StartsWith("~\\", StringComparison.Ordinal))
                ? Path.Combine(host.Home, trimmed[2..])
                : trimmed;

    private static bool HasValidPngFileName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
            return false;

        var fileName = Path.GetFileName(path);
        return !string.IsNullOrWhiteSpace(fileName)
            && fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            && fileName.Length > ".png".Length;
    }
}
