using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Logs;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class LogTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_log", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read errors and warnings from the last test game. Summary by default; pass entry_id for full detail.")]
    public string Log(
        [Description("Profile name (default: newest run).")] string? profile = null,
        [Description("Filter to one mod by package id or name.")] string? mod = null,
        [Description("Item number from summary for full stack and variants.")] int? entry_id = null,
        [Description("Include all mod/game items without limit.")] bool all = false)
    {
        try
        {
            var log = RunLog.OpenNewest(host, string.IsNullOrWhiteSpace(profile) ? null : profile);
            var filterMod = string.IsNullOrWhiteSpace(mod) ? null : log.FindMod(mod);
            var summary = log.Read();

            if (entry_id is { } id)
            {
                return McpJson.Serialize(new
                {
                    Ok = !summary.Failed,
                    Item = McpFormat.LogItemFull(summary.Find(id)),
                });
            }

            var result = new JsonObject { ["ok"] = !summary.Failed };
            var details = JsonSerializer.SerializeToNode(
                McpFormat.LogSummaryObject(summary, filterMod, all),
                McpJson.Options)!.AsObject();
            foreach (var (name, value) in details)
                result.Add(name, value?.DeepClone());
            return result.ToJsonString(McpJson.Options);
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail("log", e.Message, "loop");
        }
    }
}
