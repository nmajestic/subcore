using System.ComponentModel;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class StatusTool(HostEnvironment host, RuntimeSessionStore sessionStore, BackgroundOperations ops)
{
    [McpServerTool(Name = "subcore_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Report Subcore version, paths, active test game, or background op progress.")]
    public async Task<string> Status(
        [Description("Background op id from subcore_dev or subcore_src.")] string? op_id = null,
        [Description("Seconds (0-15) to wait for op_id before returning.")] int? wait_seconds = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(op_id))
            {
                var op = await ops.WaitForOperationAsync(op_id, wait_seconds ?? 0, cancellationToken);
                if (op is null)
                    return McpErrors.Fail("status", $"Unknown operation '{op_id}'.", "loop");

                var done = OperationStates.IsTerminal(op.State);
                var elapsed = Math.Round(((op.FinishedAt ?? DateTimeOffset.UtcNow) - op.StartedAt).TotalSeconds, 1);
                return McpJson.Serialize(new
                {
                    Ok = op.State != OperationStates.Failed,
                    OpId = op.Id,
                    op.Kind,
                    op.State,
                    Done = done,
                    op.Summary,
                    op.Mod,
                    op.Profile,
                    Pid = op.GamePid,
                    ElapsedSeconds = elapsed,
                    op.Error,
                    op.Hint,
                    Result = done ? op.Result : null,
                });
            }

            var session = sessionStore.Read();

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
                ActiveGame = session.ActiveGame,
                ActiveOperations = session.Operations
                    .Where(o => !OperationStates.IsTerminal(o.State))
                    .Select(o => new
                    {
                        OpId = o.Id,
                        o.Kind,
                        o.State,
                        o.Summary,
                        o.Mod,
                        o.Profile,
                        Pid = o.GamePid,
                        o.StartedAt,
                        o.UpdatedAt,
                    })
                    .ToArray(),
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
                catch (Exception e) when (McpErrors.IsExpected(e))
                {
                    problems.Add(e.Message);
                    return null;
                }
            }
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail("status", e, "loop");
        }
    }
}
