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
        "inspect", "eval", "trace", "ui_tree",
    };

    [McpServerTool(Name = "subcore_link_read", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Live RimWorld state, inspect/eval/trace, ui_tree, TPS, or patches.")]
    public async Task<string> LinkRead(
        [Description("ping|status|overview|pawns|things|def|storyteller|messages|perf|patches|capabilities|inspect|eval|trace|ui_tree")] string action,
        string? profile = null,
        string? socket = null,
        [Description("pawns: colonists|prisoners|animals|hostiles|all (def: colonists); patches: target; ui_tree: window; trace: Type.Method (wins over field); inspect/eval: fallback if field omitted.")] string? filter = null,
        [Description("def: defName (req); things: ThingDef filter.")] string? def = null,
        [Description("def: Def class (e.g. ThingDef).")] string? def_type = null,
        [Description("def: field name; inspect: object path (wins over filter); eval: read-only C# expr (wins over filter); trace: fallback if filter omitted.")] string? field = null,
        [Description("pawns: ID or name (detail); things: int thingIDNumber.")] string? id = null,
        [Description("patches: Harmony owner/mod ID.")] string? mod = null,
        [Description("Max items (pawns/things 30; msg/inspect/trace/ui 20; patches 100; perf 10).")] int? limit = null,
        [Description("perf: sample ticks (def 60).")] int? ticks = null,
        [Description("perf: per-method CPU/alloc.")] bool? profile_methods = null,
        [Description("inspect: max depth (def 2).")] int? depth = null,
        [Description("inspect/eval/trace: max bytes (def 4096).")] int? max_bytes = null,
        [Description("eval: ms (def 1000/max 5000); trace: ms (def 5000/max 30000).")] int? timeout_ms = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "link_read" : normalized,
                $"Unknown action '{action}'. Expected: ping, status, overview, pawns, things, def, storyteller, messages, perf, patches, capabilities, inspect, eval, trace, ui_tree.",
                "live");
        }

        try
        {
            var (method, rpcParams, error) = BuildRequest(
                normalized, filter, def, def_type, field, id, mod, limit, ticks, profile_methods, depth, max_bytes, timeout_ms);
            if (error is not null)
                return McpErrors.Fail(normalized, error, "live");

            TimeSpan? rpcTimeout = normalized == "trace"
                ? TimeSpan.FromMilliseconds(Math.Clamp(timeout_ms ?? LiveTraceEngine.DefaultTimeoutMs, 100, LiveTraceEngine.HardMaxTimeoutMs) + 5000)
                : null;

            await using var client = await ConnectAsync(host, profile, socket, timeout: rpcTimeout, ct: cancellationToken);
            var result = await client.CallAsync(method!, rpcParams, timeout: rpcTimeout, ct: cancellationToken);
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
        bool? profileMethods,
        int? depth,
        int? maxBytes,
        int? timeoutMs)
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
            case "inspect":
                {
                    var path = !string.IsNullOrWhiteSpace(field) ? field.Trim() : filter?.Trim();
                    if (string.IsNullOrWhiteSpace(path))
                        return (null, null, "field (or filter) path is required for action 'inspect'.");
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["path"] = path,
                    };
                    if (depth.HasValue)
                        p["max_depth"] = depth.Value;
                    if (limit.HasValue)
                        p["max_items"] = limit.Value;
                    if (maxBytes.HasValue)
                        p["max_bytes"] = maxBytes.Value;
                    return (LinkMethods.StateInspect, p, null);
                }
            case "eval":
                {
                    var expr = !string.IsNullOrWhiteSpace(field) ? field.Trim() : filter?.Trim();
                    if (string.IsNullOrWhiteSpace(expr))
                        return (null, null, "field (or filter) expr is required for action 'eval'.");
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["expr"] = expr,
                    };
                    if (maxBytes.HasValue)
                        p["max_bytes"] = maxBytes.Value;
                    if (timeoutMs.HasValue)
                        p["timeout_ms"] = timeoutMs.Value;
                    return (LinkMethods.StateEval, p, null);
                }
            case "trace":
                {
                    var target = !string.IsNullOrWhiteSpace(filter) ? filter.Trim() : field?.Trim();
                    if (string.IsNullOrWhiteSpace(target))
                        return (null, null, "filter (or field) target method is required for action 'trace'.");
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["target"] = target,
                    };
                    if (limit.HasValue)
                        p["limit"] = limit.Value;
                    if (timeoutMs.HasValue)
                        p["timeout_ms"] = timeoutMs.Value;
                    if (maxBytes.HasValue)
                        p["max_bytes"] = maxBytes.Value;
                    return (LinkMethods.StateTrace, p, null);
                }
            case "ui_tree":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    AddIfNotNull(p, "window", filter);
                    if (limit.HasValue)
                        p["max_windows"] = limit.Value;
                    return (LinkMethods.StateUiTree, p.Count > 0 ? p : null, null);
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
