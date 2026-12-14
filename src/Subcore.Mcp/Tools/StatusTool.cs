using System.ComponentModel;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class StatusTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Report Subcore version, paths, active test game, or background op progress.")]
    public string Status(
        [Description("Background op id from subcore_dev.")] string? op_id = null,
        [Description("Seconds (0-15) to wait for op_id before returning.")] int? wait_seconds = null)
    {
        _ = wait_seconds;
        if (!string.IsNullOrWhiteSpace(op_id))
            return McpErrors.Fail("status", $"Unknown operation '{op_id}'. Start a launch or deploy with subcore_dev first.", "loop");

        var problems = new List<string>();
        var configFile = SubcoreConfig.FilePath(host);
        var configExists = File.Exists(configFile);
        var config = Try(() => SubcoreConfig.Load(configFile)) ?? new SubcoreConfig();

        var paths = new PathResolver(host, config, new PathOverrides());
        var game = Try(paths.GameDir);
        var install = game is null ? null : Try(() => GameInstall.Read(game.Path));
        var mods = Try(paths.ModsDir);
        var projects = Try(paths.ProjectsDir);

        var runningGames = TestProfile.Running(host)
            .Select(profile => new
            {
                Profile = profile.Name,
                Pid = profile.GamePid,
                Mod = TestRun.Load(profile)?.Mod,
                Log = profile.PlayerLog,
            })
            .ToArray();

        return McpJson.Serialize(new
        {
            Ok = problems.Count == 0,
            Version = SubcoreVersion.Current,
            Config = new { Path = configFile, Exists = configExists },
            Game = game is null ? null : new { game.Path, game.Source, install?.Version, install?.SteamBuild },
            Mods = mods is null ? null : new { mods.Path, mods.Source },
            Projects = projects is null ? null : new { projects.Path, projects.Source },
            GameRunning = runningGames.Length > 0,
            RunningGames = runningGames,
            Warnings = install?.Warnings ?? [],
            Problems = problems.Distinct().ToArray(),
        });

        T? Try<T>(Func<T> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is SubcoreException or IOException or UnauthorizedAccessException)
            {
                problems.Add(e.Message);
                return null;
            }
        }
    }
}
