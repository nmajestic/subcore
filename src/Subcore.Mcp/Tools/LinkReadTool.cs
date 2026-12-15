using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class LinkReadTool(HostEnvironment host)
{
    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "ping", "status", "overview", "pawns", "things", "def",
        "storyteller", "messages", "perf", "patches", "capabilities",
    };

    [McpServerTool(Name = "subcore_link_read", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Live RimWorld state, TPS, or Harmony patches.")]
    public async Task<string> LinkRead(
        [Description("ping|status|overview|pawns|things|def|storyteller|messages|perf|patches|capabilities")] string action,
        string? profile = null,
        string? socket = null,
        string? filter = null,
        string? def = null,
        string? def_type = null,
        string? field = null,
        string? id = null,
        string? mod = null,
        int? limit = null,
        int? ticks = null,
        bool? profile_methods = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "link_read" : normalized,
                $"Unknown action '{action}'. Expected: ping, status, overview, pawns, things, def, storyteller, messages, perf, patches, capabilities.",
                "live");
        }

        try
        {
            var (method, rpcParams, error) = BuildRequest(
                normalized, filter, def, def_type, field, id, mod, limit, ticks, profile_methods);
            if (error is not null)
                return McpErrors.Fail(normalized, error, "live");

            await using var client = await ConnectAsync(host, profile, socket, ct: cancellationToken);
            var result = await client.CallAsync(method!, rpcParams, ct: cancellationToken);
            return McpJson.Serialize(new
            {
                Ok = true,
                Action = normalized,
                Result = result.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : result,
            });
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, "live");
        }
    }

    internal static Task<LinkClient> ConnectAsync(
        HostEnvironment host,
        string? profile,
        string? socket,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(socket))
            return LinkClient.ConnectAsync(socket.Trim(), timeout, ct);

        return LinkClient.ConnectActiveAsync(
            host,
            string.IsNullOrWhiteSpace(profile) ? null : profile.Trim(),
            timeout,
            ct);
    }

    private static (string? Method, object? Params, string? Error) BuildRequest(
        string action,
        string? filter,
        string? def,
        string? defType,
        string? field,
        string? id,
        string? mod,
        int? limit,
        int? ticks,
        bool? profileMethods)
    {
        switch (action)
        {
            case "ping":
                return (LinkMethods.Ping, null, null);
            case "status":
                return (LinkMethods.Status, null, null);
            case "overview":
                return (LinkMethods.StateOverview, null, null);
            case "storyteller":
                return (LinkMethods.StateStoryteller, null, null);
            case "capabilities":
                return (LinkMethods.ReloadCapabilities, null, null);
            case "pawns":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    AddIfNotNull(p, "filter", filter);
                    AddIfNotNull(p, "id", id);
                    if (limit.HasValue)
                        p["limit"] = limit.Value;
                    return (LinkMethods.StatePawns, p.Count > 0 ? p : null, null);
                }
            case "things":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    AddIfNotNull(p, "def", def);
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        if (int.TryParse(id.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var intId))
                            p["id"] = intId;
                        else
                            p["id"] = id.Trim();
                    }
                    if (limit.HasValue)
                        p["limit"] = limit.Value;
                    return (LinkMethods.StateThings, p.Count > 0 ? p : null, null);
                }
            case "def":
                {
                    if (string.IsNullOrWhiteSpace(def))
                        return (null, null, "def is required for action 'def'.");
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["def_name"] = def.Trim(),
                    };
                    AddIfNotNull(p, "def_type", defType);
                    AddIfNotNull(p, "field", field);
                    return (LinkMethods.StateDef, p, null);
                }
            case "messages":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    if (limit.HasValue)
                        p["limit"] = limit.Value;
                    return (LinkMethods.StateMessages, p.Count > 0 ? p : null, null);
                }
            case "perf":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["sample_ticks"] = ticks ?? 60,
                    };
                    if (profileMethods == true)
                        p["profile_methods"] = true;
                    if (limit.HasValue)
                        p["top"] = MethodProfileAggregator.ClampTopN(limit.Value);
                    return (LinkMethods.StatePerf, p, null);
                }
            case "patches":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    AddIfNotNull(p, "mod", mod);
                    AddIfNotNull(p, "target", filter);
                    if (limit.HasValue)
                        p["limit"] = limit.Value;
                    return (LinkMethods.HarmonyPatches, p.Count > 0 ? p : null, null);
                }
            default:
                return (null, null, $"Unknown action '{action}'.");
        }
    }

    internal static void AddIfNotNull(Dictionary<string, object?> dict, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            dict[key] = value.Trim();
    }
}
