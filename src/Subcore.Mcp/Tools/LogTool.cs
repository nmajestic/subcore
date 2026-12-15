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
        var fullPath = host.FullPath(saveFile.Trim(), Environment.CurrentDirectory);
        var canonicalPath = ResolveRealPath(fullPath);

        if (!HasSaveExtension(fullPath) || !HasSaveExtension(canonicalPath))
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
                ProjectsBoundary.IsInsideRoot(canonicalPath, ResolveRealPath(root)));
            if (!insideAllowedRoot && hasProjectsDir)
            {
                try
                {
                    ProjectsBoundary.RequireInsideProjectsRoot(canonicalPath, paths, "save_file");
                    insideAllowedRoot = true;
                }
                catch (SubcoreException)
                {
                }
            }

            if (!insideAllowedRoot)
            {
                throw new SubcoreException(
                    $"Refusing to inspect save_file outside allowed roots ({string.Join(", ", allowedRoots)}): '{fullPath}'. Place the save under your projects folder, RimWorld Saves directory, or Subcore cache, or set SUBCORE_ALLOW_OUTSIDE_PROJECTS=1.");
            }
        }

        return canonicalPath;
    }

    private static bool HasSaveExtension(string path) =>
        path.EndsWith(".rws", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".rws.old", StringComparison.OrdinalIgnoreCase);

    private static string ResolveRealPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
            return full;

        var relative = full[root.Length..];
        var parts = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if (File.Exists(current))
            {
                var target = new FileInfo(current).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                if (!string.IsNullOrEmpty(target))
                    current = Path.GetFullPath(target);
            }
            else if (Directory.Exists(current))
            {
                var target = new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                if (!string.IsNullOrEmpty(target))
                    current = Path.GetFullPath(target);
            }
            else if (new FileInfo(current).LinkTarget is { Length: > 0 } danglingTarget)
            {
                var baseDir = Path.GetDirectoryName(current) ?? root;
                current = Path.GetFullPath(danglingTarget, baseDir);
            }
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
    }
}
