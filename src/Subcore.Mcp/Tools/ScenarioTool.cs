using System.ComponentModel;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Core.Scenarios;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class ScenarioTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_scenario", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Validate or run RimWorld scenarios.")]
    public async Task<string> Scenario(
        [Description("validate|run")] string action,
        [Description("Scenario YAML.")] string file,
        string? mod = null,
        string? profile = null,
        string? socket = null,
        bool running = false,
        bool? storyteller_only = null,
        string[]? seeds = null,
        int? repeat = null,
        bool headless = true,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized is not ("validate" or "run"))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "scenario" : normalized,
                $"Unknown action '{action}'. Expected: validate, run.",
                "scenario");
        }

        if (string.IsNullOrWhiteSpace(file))
            return McpErrors.Fail(normalized, "file is required.", "scenario");

        try
        {
            var trimmedFile = file.Trim();
            ModRepo? modRepo = null;
            if (normalized == "validate")
            {
                if (!string.IsNullOrWhiteSpace(mod))
                {
                    modRepo = await ModPathResolver.ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
                }
                else if (!Path.IsPathRooted(trimmedFile) && !File.Exists(host.FullPath(trimmedFile, Environment.CurrentDirectory)))
                {
                    modRepo = await ModPathResolver.TryResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(mod) || (!running && string.IsNullOrWhiteSpace(socket)))
            {
                modRepo = await ModPathResolver.ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
            }
            else if (!Path.IsPathRooted(trimmedFile) && !File.Exists(host.FullPath(trimmedFile, Environment.CurrentDirectory)))
            {
                modRepo = await ModPathResolver.TryResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
            }

            var fullPath = ResolveScenarioFilePath(trimmedFile, modRepo);
            if (normalized == "validate")
            {
                var def = ScenarioParser.ParseFile(fullPath);
                return McpJson.Serialize(new
                {
                    Ok = true,
                    Action = "validate",
                    def.Name,
                    def.SourcePath,
                    def.Seed,
                    def.Repeat,
                    def.Seeds,
                    def.MapSize,
                    def.Storyteller,
                    def.Difficulty,
                    def.StorytellerOnlyMode,
                    def.RunTicks,
                    def.RunDays,
                    SetupSteps = def.Setup.Count,
                    Assertions = def.Assertions.Count,
                });
            }

            var runOptions = new ScenarioRunOptions(
                Profile: string.IsNullOrWhiteSpace(profile) ? null : profile.Trim(),
                UseRunningGame: running,
                Headless: headless,
                StorytellerOnlyOverride: storyteller_only,
                SeedOverrides: seeds is { Length: > 0 } ? seeds : null,
                RepeatOverride: repeat);

            ScenarioRunner runner;
            if (!string.IsNullOrWhiteSpace(socket))
            {
                var socketPath = socket.Trim();
                runner = new ScenarioRunner(async (_, _, opts, ct) =>
                {
                    var client = await LinkClient.ConnectAsync(socketPath, opts.RpcTimeout, ct).ConfigureAwait(false);
                    return new SocketScenarioSession(client);
                });
            }
            else
            {
                var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                var paths = new PathResolver(host, config, new PathOverrides());
                runner = new ScenarioRunner(host, config, paths);
            }

            var report = await runner.RunFileAsync(fullPath, modRepo, runOptions, cancellationToken);
            return McpJson.Serialize(new
            {
                report.Ok,
                Action = "run",
                report.ScenarioName,
                report.SourcePath,
                report.TotalWallSeconds,
                report.SeedsRun,
                report.SeedsPassed,
                report.SeedsFailed,
                report.Error,
                Text = ScenarioAssertionEvaluator.FormatReport(report),
                report.Runs,
            });
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, "scenario");
        }
    }

    private string ResolveScenarioFilePath(string trimmedFile, ModRepo? modRepo)
    {
        if (Path.IsPathRooted(trimmedFile))
            return Path.GetFullPath(trimmedFile);

        if (modRepo is not null)
        {
            var modCandidate = Path.GetFullPath(Path.Combine(modRepo.Root, trimmedFile));
            if (File.Exists(modCandidate))
                return modCandidate;
        }

        var cwdCandidate = host.FullPath(trimmedFile, Environment.CurrentDirectory);
        if (File.Exists(cwdCandidate))
            return cwdCandidate;

        if (modRepo is not null)
            return Path.GetFullPath(Path.Combine(modRepo.Root, trimmedFile));

        return cwdCandidate;
    }

    private sealed class SocketScenarioSession(LinkClient client) : IScenarioSession
    {
        public LinkClient Client { get; } = client;

        public (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts() => (0, 0, []);

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }
}
