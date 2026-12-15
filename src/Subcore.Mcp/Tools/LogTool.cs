using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Logs;
using Subcore.Core.Saves;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class LogTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_log", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read test game log errors/warnings (summary, delta via since, entry_id, or .rws save_file).")]
    public string Log(
        [Description("Profile (default: newest).")] string? profile = null,
        [Description("Mod packageId or name.")] string? mod = null,
        [Description("Summary item # for detail.")] int? entry_id = null,
        [Description("Return all items.")] bool all = false,
        [Description("Cursor for delta.")] string? since = null,
        [Description(".rws save to inspect.")] string? save_file = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(save_file))
            {
                string? gameDir = null;
                try
                {
                    var cfg = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                    gameDir = new PathResolver(host, cfg, new PathOverrides()).GameDir().Path;
                }
                catch (SubcoreException)
                {
                }

                return SaveMcpAdapter.InspectJson(
                    host.FullPath(save_file.Trim(), Environment.CurrentDirectory),
                    mod,
                    limit: null,
                    gameDir: gameDir);
            }
            var log = RunLog.OpenNewest(host, string.IsNullOrWhiteSpace(profile) ? null : profile);
            var filterMod = string.IsNullOrWhiteSpace(mod) ? null : log.FindMod(mod);
            var summary = entry_id is not null || string.IsNullOrWhiteSpace(since)
                ? log.Read()
                : log.Read(since.Trim());

            if (entry_id is { } id)
            {
                return McpJson.Serialize(new
                {
                    Ok = !summary.Failed,
                    UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
                    Cursor = summary.Cursor,
                    Item = McpFormat.LogItemFull(summary.Find(id)),
                });
            }

            var result = new JsonObject
            {
                ["ok"] = !summary.Failed,
                ["untrusted_data_notice"] = ProjectsBoundary.UntrustedDataNotice,
            };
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
