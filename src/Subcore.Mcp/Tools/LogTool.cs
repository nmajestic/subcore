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
        [Description("Profile (def: newest; ignored w/ save_file).")] string? profile = null,
        [Description("Filter log or save_file by mod packageId/name.")] string? mod = null,
        [Description("1-based item # for stack trace (ignores since/all).")] int? entry_id = null,
        [Description("All items (ignored w/ entry_id/save_file).")] bool all = false,
        [Description("Delta cursor (ignored w/ entry_id/save_file).")] string? since = null,
        [Description(".rws/.rws.old path (projects/Saves/cache) for save forensics; ignores profile/entry_id/all/since (honors mod).")] string? save_file = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(save_file))
            {
                var cfg = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                var paths = new PathResolver(host, cfg, new PathOverrides());
                var resolvedSavePath = ValidateSaveFilePath(save_file, host, paths);

                string? gameDir = null;
                try
                {
                    gameDir = paths.GameDir().Path;
                }
                catch (SubcoreException)
                {
                }

                return SaveMcpAdapter.InspectJson(
                    resolvedSavePath,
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

    private static string ValidateSaveFilePath(string saveFile, HostEnvironment host, PathResolver paths)
    {
        var trimmed = saveFile.Trim();
        var expanded = trimmed == "~"
            ? host.Home
            : trimmed.StartsWith("~/", StringComparison.Ordinal)
                || (host.IsWindows && trimmed.StartsWith("~\\", StringComparison.Ordinal))
                ? Path.Combine(host.Home, trimmed[2..])
                : trimmed;
        var canonicalPath = ProjectsBoundary.Canonicalize(expanded);

        if (!HasSaveExtension(trimmed) || !HasSaveExtension(canonicalPath))
            throw new SubcoreException("save_file must point to a .rws or .rws.old RimWorld save file.");

        var allowOutside = string.Equals(
            host.Variable("SUBCORE_ALLOW_OUTSIDE_PROJECTS")
                ?? Environment.GetEnvironmentVariable("SUBCORE_ALLOW_OUTSIDE_PROJECTS"),
            "1",
            StringComparison.Ordinal);

        if (!allowOutside)
        {
            var allowedRoots = new List<string>();
            var hasProjectsDir = false;
            try
            {
                allowedRoots.Add(paths.ProjectsDir().Path);
                hasProjectsDir = true;
            }
            catch (SubcoreException)
            {
            }

            allowedRoots.Add(PlatformPaths.RimWorldSavesDir(host));
            allowedRoots.Add(host.SubcoreCacheDir);

            var insideAllowedRoot = allowedRoots.Any(root =>
                ProjectsBoundary.IsInsideRoot(canonicalPath, root));
            if (!insideAllowedRoot && hasProjectsDir)
            {
                try
                {
                    ProjectsBoundary.RequireInsideProjectsRoot(
                        canonicalPath,
                        paths,
                        "save_file",
                        ignoreProjects: null,
                        host: host);
                    insideAllowedRoot = true;
                }
                catch (SubcoreException)
                {
                }
            }

            if (!insideAllowedRoot)
            {
                throw new SubcoreException(
                    $"Refusing to inspect save_file outside allowed roots ({string.Join(", ", allowedRoots)}): '{canonicalPath}'. Place the save under your projects folder, RimWorld Saves directory, or Subcore cache, or set SUBCORE_ALLOW_OUTSIDE_PROJECTS=1.");
            }
        }

        return canonicalPath;
    }

    private static bool HasSaveExtension(string path) =>
        path.EndsWith(".rws", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".rws.old", StringComparison.OrdinalIgnoreCase);
}
