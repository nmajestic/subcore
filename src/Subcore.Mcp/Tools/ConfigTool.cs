using System.ComponentModel;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class ConfigTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_config", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Get/set paths & profiles.")]
    public string Config(
        [Description("get|set")] string action = "get",
        [Description("RimWorld dir ('' clears).")] string? game_dir = null,
        [Description("Mods dir ('' clears).")] string? mods_dir = null,
        [Description("Projects dir ('' clears).")] string? projects_dir = null,
        [Description("Profile name.")] string? profile_name = null,
        [Description("Profile mod IDs.")] string[]? profile_mods = null,
        [Description("Remove profile.")] bool remove_profile = false)
    {
        var act = action.Trim().ToLowerInvariant();
        try
        {
            return act switch
            {
                "get" => BuildResponse("get"),
                "set" => Set(game_dir, mods_dir, projects_dir, profile_name, profile_mods, remove_profile),
                _ => McpErrors.Fail(act, $"Unknown action '{action}'. Use get or set."),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(act, e.Message);
        }
    }

    private string Set(
        string? gameDir,
        string? modsDir,
        string? projectsDir,
        string? profileName,
        string[]? profileMods,
        bool removeProfile)
    {
        var configFile = SubcoreConfig.FilePath(host);
        var current = SubcoreConfig.Load(configFile);
        var profiles = new Dictionary<string, ProfileConfig>(current.Profiles, StringComparer.Ordinal);

        if (profileName is not null)
        {
            _ = TestProfile.Open(host, profileName);
            if (removeProfile)
                profiles.Remove(profileName);
            else
                profiles[profileName] = new ProfileConfig { Mods = profileMods ?? [] };
        }

        var updated = current with
        {
            GameDir = Override(gameDir, current.GameDir),
            ModsDir = Override(modsDir, current.ModsDir),
            ProjectsDir = Override(projectsDir, current.ProjectsDir),
            Profiles = profiles,
        };
        updated.Save(configFile);
        return BuildResponse("set");
    }

    private string BuildResponse(string actionName)
    {
        var problems = new List<string>();
        var configFile = SubcoreConfig.FilePath(host);
        var configExists = File.Exists(configFile);
        var config = Try(() => SubcoreConfig.Load(configFile)) ?? new SubcoreConfig();

        var paths = new PathResolver(host, config, new PathOverrides());
        var game = Try(paths.GameDir);
        var install = game is null ? null : Try(() => GameInstall.Read(game.Path));
        var mods = Try(paths.ModsDir);
        var projects = Try(paths.ProjectsDir);
        var resolvedModels = Try(() => ModelRoutingResolver.Resolve(config));

        return McpJson.Serialize(new
        {
            Ok = problems.Count == 0,
            Action = actionName,
            Config = new { Path = configFile, Exists = configExists },
            Game = game is null ? null : new { game.Path, game.Source },
            install?.Version,
            install?.SteamBuild,
            Mods = mods is null ? null : new { mods.Path, mods.Source },
            Projects = projects is null ? null : new { projects.Path, projects.Source },
            config.Profiles,
            config.IgnoreProjects,
            Models = resolvedModels is null
                ? null
                : new
                {
                    resolvedModels.Enabled,
                    resolvedModels.Parallel,
                    Aliases = resolvedModels.Aliases.ToDictionary(
                        kv => kv.Key,
                        kv => new
                        {
                            kv.Value.Provider,
                            kv.Value.Model,
                            kv.Value.Tier,
                            kv.Value.Effort,
                        },
                        StringComparer.Ordinal),
                    Roles = resolvedModels.Roles.Select(r => new
                    {
                        r.Role,
                        r.IsBuiltIn,
                        r.ReadOnly,
                        Source = r.Source.ToString().ToLowerInvariant(),
                        Target = r.Target is null ? null : new
                        {
                            r.Target.Provider,
                            r.Target.Model,
                            r.Target.Tier,
                            r.Target.Effort,
                            Alias = r.Target.AliasName,
                        },
                        Fallback = r.Fallback is null ? null : new
                        {
                            r.Fallback.Provider,
                            r.Fallback.Model,
                            r.Fallback.Tier,
                            r.Fallback.Effort,
                            Alias = r.Fallback.AliasName,
                        },
                    }).ToArray(),
                },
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

    private static string? Override(string? value, string? existing) =>
        value is null ? existing
        : string.IsNullOrWhiteSpace(value) ? null
        : value.Trim();
}
