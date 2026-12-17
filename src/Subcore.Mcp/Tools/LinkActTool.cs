using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Launch;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class LinkActTool(HostEnvironment host)
{
    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "spawn", "incident", "time", "pawn", "dev_action", "save_reload", "reload_xml", "reload_csharp",
    };

    [McpServerTool(Name = "subcore_link_act", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Live RimWorld dev actions or XML/C# hot reload.")]
    public async Task<string> LinkAct(
        [Description("spawn|incident|time|pawn|dev_action|save_reload|reload_xml|reload_csharp")] string action,
        string? profile = null,
        string? socket = null,
        [Description("spawn: ThingDef/PawnKindDef; incident: IncidentDef; pawn: ID/name; dev_action: name (omit to list); save_reload: save name (def: subcore_roundtrip).")] string? target = null,
        [Description("pawn: damage|heal|kill|add_hediff|remove_hediff|draft|undraft.")] string? op = null,
        [Description("pawn add_hediff/remove_hediff: HediffDef (req).")] string? hediff = null,
        [Description("pawn add_hediff: initial severity (>0).")] double? severity = null,
        [Description("spawn: 1-100 (def 1).")] int? count = null,
        [Description("spawn/dev_action: X.")] int? x = null,
        [Description("spawn/dev_action: Z.")] int? z = null,
        int? ticks = null,
        double? days = null,
        [Description("time: Paused|Normal|Fast|Superfast|Ultrafast or 0-4.")] string? speed = null,
        bool? pause = null,
        [Description("incident: threat points (def: colony).")] double? points = null,
        [Description("incident: force execution (def: true); false checks normal conditions.")] bool force = true,
        [Description("reload_xml: packageId; reload_csharp: mod path/id.")] string? mod = null,
        [Description("reload_xml: XML paths.")] string[]? files = null,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "link_act" : normalized,
                $"Unknown action '{action}'. Expected: spawn, incident, time, pawn, dev_action, save_reload, reload_xml, reload_csharp.",
                "live");
        }

        try
        {
            if (normalized == "reload_csharp")
            {
                var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                var paths = new PathResolver(host, config, new PathOverrides());
                ModRepo modRepo;
                if (ModPathResolver.IsDefaultCurrentDirectory(mod))
                {
                    var activeGame = string.IsNullOrWhiteSpace(mod)
                        ? new RuntimeSessionStore(host).ActiveGame()
                        : null;
                    if (activeGame?.ModRoot is not null
                        && (profile is null || string.Equals(activeGame.Profile, profile, StringComparison.Ordinal))
                        && ModRepo.IsRepo(activeGame.ModRoot))
                    {
                        modRepo = ModRepo.Open(activeGame.ModRoot);
                    }
                    else
                    {
                        modRepo = await ModPathResolver.ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    modRepo = CSharpHotReloadCoordinator.ResolveMod(host, mod, profile, paths);
                }

                ProjectsBoundary.RequireInsideProjectsRoot(modRepo.Root, paths, "reload_csharp");
                var reloadResult = await CSharpHotReloadCoordinator.Shared
                    .ReloadCSharpAsync(host, modRepo, profile, socket, ct: cancellationToken)
                    .ConfigureAwait(false);
                var errorText = reloadResult.Ok
                    ? null
                    : McpErrors.OneLine(reloadResult.Error ?? reloadResult.Summary ?? "C# hot reload failed.");
                return McpJson.Serialize(new
                {
                    reloadResult.Ok,
                    Action = normalized,
                    reloadResult.Reloaded,
                    reloadResult.RestartRequired,
                    reloadResult.UpdatedMethodsCount,
                    reloadResult.RudeEdits,
                    reloadResult.ElapsedSeconds,
                    reloadResult.AssemblyName,
                    reloadResult.RegeneratedPatches,
                    reloadResult.Summary,
                    Error = errorText,
                    Hint = reloadResult.Ok ? null : "See the `live` skill.",
                });
            }

            var (method, rpcParams, error) = BuildRequest(
                normalized, target, op, hediff, severity, count, x, z, ticks, days, speed, pause, points, force, mod, files);
            if (error is not null)
                return McpErrors.Fail(normalized, error, "live");

            await using var client = await LinkReadTool.ConnectAsync(host, profile, socket, ct: cancellationToken);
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

    private static (string? Method, object? Params, string? Error) BuildRequest(
        string action,
        string? target,
        string? op,
        string? hediff,
        double? severity,
        int? count,
        int? x,
        int? z,
        int? ticks,
        double? days,
        string? speed,
        bool? pause,
        double? points,
        bool force,
        string? mod,
        string[]? files)
    {
        switch (action)
        {
            case "spawn":
                {
                    if (string.IsNullOrWhiteSpace(target))
                        return (null, null, "target is required for action 'spawn'.");
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal) { ["def"] = target.Trim() };
                    if (count.HasValue)
                        p["count"] = count.Value;
                    if (x.HasValue)
                        p["x"] = x.Value;
                    if (z.HasValue)
                        p["z"] = z.Value;
                    return (LinkMethods.ActSpawn, p, null);
                }
            case "incident":
                {
                    if (string.IsNullOrWhiteSpace(target))
                        return (null, null, "target is required for action 'incident'.");
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["def"] = target.Trim(),
                        ["forced"] = force,
                    };
                    if (points.HasValue)
                        p["points"] = points.Value;
                    return (LinkMethods.ActIncident, p, null);
                }
            case "time":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    LinkReadTool.AddIfNotNull(p, "speed", speed);
                    if (pause.HasValue)
                        p["paused"] = pause.Value;
                    if (ticks.HasValue)
                        p["ticks"] = ticks.Value;
                    if (days.HasValue)
                        p["days"] = days.Value;
                    return (LinkMethods.ActTime, p.Count > 0 ? p : null, null);
                }
            case "pawn":
                {
                    PawnActionRequest validated;
                    try
                    {
                        validated = ActionContracts.ValidatePawnAction(
                            action: op,
                            target: target,
                            hediff: hediff,
                            severity: severity);
                    }
                    catch (LinkTransportException ex)
                    {
                        return (null, null, ex.Message);
                    }

                    var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["target"] = validated.Target,
                        ["action"] = validated.Action,
                    };
                    LinkReadTool.AddIfNotNull(p, "hediff", validated.Hediff);
                    if (validated.Severity.HasValue)
                        p["severity"] = validated.Severity.Value;
                    return (LinkMethods.ActPawn, p, null);
                }
            case "dev_action":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    if (string.IsNullOrWhiteSpace(target))
                        p["list"] = true;
                    else
                        p["name"] = target.Trim();
                    if (x.HasValue)
                        p["x"] = x.Value;
                    if (z.HasValue)
                        p["z"] = z.Value;
                    return (LinkMethods.ActDevAction, p, null);
                }
            case "save_reload":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    LinkReadTool.AddIfNotNull(p, "save_name", target);
                    return (LinkMethods.ActSaveReload, p.Count > 0 ? p : null, null);
                }
            case "reload_xml":
                {
                    var p = new Dictionary<string, object?>(StringComparer.Ordinal);
                    LinkReadTool.AddIfNotNull(p, "mod_package_id", mod);
                    if (files is { Length: > 0 })
                    {
                        var xmlFiles = files.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToArray();
                        if (xmlFiles.Length > 0)
                            p["changed_xml_files"] = xmlFiles;
                    }
                    return (LinkMethods.ReloadXml, p.Count > 0 ? p : null, null);
                }
            default:
                return (null, null, $"Unknown action '{action}'.");
        }
    }
}
