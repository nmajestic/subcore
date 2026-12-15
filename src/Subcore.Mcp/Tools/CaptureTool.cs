using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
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

    [McpServerTool(Name = "subcore_capture", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Capture RimWorld screen, window, def, or map PNG.")]
    public async Task<IReadOnlyList<ContentBlock>> Capture(
        [Description("windows|screen|window|def|map")] string action,
        [Description("Window or defName.")] string? target = null,
        string? profile = null,
        string? socket = null,
        [Description("north|south|east|west")] string? rotation = null,
        bool all_rotations = false,
        int size = 256,
        int? x = null,
        int? z = null,
        float? zoom = null,
        int max_width = 1280,
        string? out_path = null,
        bool inline = false,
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
            await using var client = await LinkReadTool.ConnectAsync(host, profile, socket, ct: cancellationToken);
            var service = new VisualCaptureService(host);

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

            if (normalized == "def" && string.IsNullOrWhiteSpace(target))
            {
                return [new TextContentBlock { Text = McpErrors.Fail("def", "target (defName) is required for action 'def'.", "live") }];
            }

            var resolvedOutPath = string.IsNullOrWhiteSpace(out_path)
                ? null
                : host.FullPath(out_path.Trim(), Environment.CurrentDirectory);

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
}
