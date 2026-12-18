using System.CommandLine;
using System.Globalization;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Core.Scenarios;

namespace Subcore.Cli.Commands;

public static class ScenarioCommand
{
    public static Command Create()
    {
        var command = new Command("scenario", "Validate or run deterministic RimWorld 1.7 test scenarios through Subcore Link.");
        command.Subcommands.Add(CreateValidate());
        command.Subcommands.Add(CreateRun());
        return command;
    }

    private static Command CreateValidate()
    {
        var fileArg = new Argument<string?>("file")
        {
            Description = "Path to the scenario YAML or JSON file (defaults to discovering scenarios under <mod>/Scenarios/).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var modOpt = new Option<string?>("--mod")
        {
            Description = "Mod folder path (defaults to auto-discovering from the current folder).",
            HelpName = "path",
        };
        var cmd = new Command("validate", "Validate a scenario file and print its resolved configuration.") { fileArg, modOpt };

        cmd.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            try
            {
                var rawFile = args.GetValue(fileArg);
                var modPath = args.GetValue(modOpt);

                if (!string.IsNullOrWhiteSpace(rawFile))
                {
                    var file = Path.GetFullPath(rawFile);
                    var scenario = ScenarioParser.ParseFile(file);
                    return FinishSingleValidate(reporter, scenario);
                }

                var mod = !string.IsNullOrWhiteSpace(modPath)
                    ? ModRepo.Find(Path.GetFullPath(modPath))
                    : ModRepo.Find(Directory.GetCurrentDirectory());
                var files = DiscoverScenarioFiles(mod.Root, "validate");

                if (files.Count == 1)
                {
                    var scenario = ScenarioParser.ParseFile(files[0]);
                    return FinishSingleValidate(reporter, scenario);
                }

                var results = new List<(string File, ScenarioDefinition? Scenario, IReadOnlyList<string>? Seeds, string? Error)>(files.Count);
                foreach (var file in files)
                {
                    try
                    {
                        var scenario = ScenarioParser.ParseFile(file);
                        var seeds = scenario.ExpandSeeds();
                        results.Add((file, scenario, seeds, null));
                    }
                    catch (Exception ex) when (Reporter.IsExpected(ex))
                    {
                        results.Add((file, null, null, ex.Message));
                    }
                }

                var passedCount = results.Count(r => r.Error is null);
                var failedCount = results.Count - passedCount;
                var allOk = failedCount == 0;
                var status = allOk ? "PASS" : "FAIL";
                var summaryHeader = $"[{status}] {passedCount}/{results.Count} scenarios valid";
                var itemTexts = results.Select(r => r.Error is null
                    ? string.Join('\n',
                        $"Scenario: {r.Scenario!.Name} ({Path.GetFileName(r.File)})",
                        $"Seeds ({r.Seeds!.Count}): {string.Join(", ", r.Seeds)}",
                        $"Run ticks: {r.Scenario.EffectiveRunTicks}",
                        $"Setup steps: {r.Scenario.Setup.Count}",
                        $"Assertions: {r.Scenario.Assertions.Count}")
                    : $"FAIL {Path.GetFileName(r.File)}: {r.Error}");
                var combinedText = summaryHeader + "\n\n" + string.Join("\n\n", itemTexts);
                var combinedError = allOk
                    ? null
                    : string.Join("; ", results
                        .Where(r => r.Error is not null)
                        .Select(r => $"{Path.GetFileName(r.File)}: {r.Error}"));

                return reporter.Finish(
                    combinedText,
                    new
                    {
                        ScenariosValidated = results.Count,
                        ScenariosPassed = passedCount,
                        ScenariosFailed = failedCount,
                        Scenarios = results.Select(r => r.Error is null
                            ? (object)new
                            {
                                Ok = true,
                                r.Scenario!.Name,
                                r.Scenario.SourcePath,
                                SeedCount = r.Seeds!.Count,
                                Seeds = r.Seeds,
                                r.Scenario.EffectiveRunTicks,
                                SetupSteps = r.Scenario.Setup.Count,
                                Assertions = r.Scenario.Assertions.Count,
                                r.Scenario.Storyteller,
                                r.Scenario.Difficulty,
                                r.Scenario.StorytellerOnlyMode,
                                r.Scenario.AllowErrors,
                                r.Scenario.MaxWallSeconds,
                            }
                            : new
                            {
                                Ok = false,
                                SourcePath = r.File,
                                r.Error,
                            }).ToList(),
                    },
                    allOk ? ExitCodes.Success : ExitCodes.Failure,
                    combinedError);
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                return reporter.Error(e.Message);
            }
        });

        return cmd;
    }

    private static int FinishSingleValidate(Reporter reporter, ScenarioDefinition scenario)
    {
        var seeds = scenario.ExpandSeeds();

        var text = string.Join('\n',
            $"Scenario: {scenario.Name}",
            $"Seeds ({seeds.Count}): {string.Join(", ", seeds)}",
            $"Run ticks: {scenario.EffectiveRunTicks}",
            $"Setup steps: {scenario.Setup.Count}",
            $"Assertions: {scenario.Assertions.Count}");

        return reporter.Finish(
            text,
            new
            {
                scenario.Name,
                scenario.SourcePath,
                SeedCount = seeds.Count,
                Seeds = seeds,
                scenario.EffectiveRunTicks,
                SetupSteps = scenario.Setup.Count,
                Assertions = scenario.Assertions.Count,
                scenario.Storyteller,
                scenario.Difficulty,
                scenario.StorytellerOnlyMode,
                scenario.AllowErrors,
                scenario.MaxWallSeconds,
            });
    }

    private static Command CreateRun()
    {
        var fileArg = new Argument<string?>("file")
        {
            Description = "Path to the scenario YAML or JSON file (defaults to discovering scenarios under <mod>/Scenarios/).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var modOpt = new Option<string?>("--mod")
        {
            Description = "Mod folder path (defaults to auto-discovering from the scenario file or current folder).",
            HelpName = "path",
        };
        var profileOpt = new Option<string?>("--profile")
        {
            Description = "Test profile name.",
            HelpName = "name",
        };
        var runningOpt = new Option<bool>("--running")
        {
            Description = "Reuse an active running game via Subcore Link.",
        };
        var socketOpt = new Option<string?>("--socket")
        {
            Description = "Direct Unix socket path to connect to.",
            HelpName = "path",
        };
        var keepOpenOpt = new Option<bool>("--keep-open")
        {
            Description = "Keep the launched game open after the scenario finishes.",
        };
        var guiOpt = new Option<bool>("--gui")
        {
            Description = "Show the game window instead of running headless.",
        };
        var storytellerOnlyOpt = new Option<bool?>("--storyteller-only")
        {
            Description = "Override storyteller_only_mode in the scenario.",
        };
        var seedOpt = new Option<string[]?>("--seed")
        {
            Description = "Override scenario seed(s) (repeatable or comma-separated).",
            HelpName = "seed",
        };
        var repeatOpt = new Option<int?>("--repeat")
        {
            Description = "Override repeat count for seed expansion.",
            HelpName = "n",
        };
        var timeoutOpt = new Option<int?>("--timeout")
        {
            Description = "RPC timeout in seconds.",
            HelpName = "seconds",
        };

        repeatOpt.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var repeat) && repeat <= 0)
                result.AddError("--repeat must be at least 1.");
        });
        timeoutOpt.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var seconds) && seconds <= 0)
                result.AddError("--timeout must be more than 0 seconds.");
        });

        var cmd = new Command("run", "Execute a scenario against RimWorld through Subcore Link.")
        {
            fileArg,
            modOpt,
            profileOpt,
            runningOpt,
            socketOpt,
            keepOpenOpt,
            guiOpt,
            storytellerOnlyOpt,
            seedOpt,
            repeatOpt,
            timeoutOpt,
        };

        cmd.SetAction(async (args, ct) =>
        {
            var reporter = Reporter.For(args);
            try
            {
                var rawFile = args.GetValue(fileArg);
                var modPath = args.GetValue(modOpt);
                var profile = args.GetValue(profileOpt);
                var running = args.GetValue(runningOpt);
                var socketPath = args.GetValue(socketOpt);
                var keepOpen = args.GetValue(keepOpenOpt);
                var gui = args.GetValue(guiOpt);
                var storytellerOnly = args.GetValue(storytellerOnlyOpt);
                var seedOverrides = ParseSeeds(args.GetValue(seedOpt));
                var repeatOverride = args.GetValue(repeatOpt);
                var timeoutSeconds = args.GetValue(timeoutOpt);

                var runOptions = new ScenarioRunOptions(
                    Profile: profile,
                    UseRunningGame: running,
                    KeepGameOpen: keepOpen,
                    Headless: !gui,
                    StorytellerOnlyOverride: storytellerOnly,
                    SeedOverrides: seedOverrides,
                    RepeatOverride: repeatOverride,
                    RpcTimeout: timeoutSeconds is > 0 ? TimeSpan.FromSeconds(timeoutSeconds.Value) : null);

                IReadOnlyList<string> files;
                ModRepo? mod = null;

                if (!string.IsNullOrWhiteSpace(rawFile))
                {
                    var fullFile = Path.GetFullPath(rawFile);
                    files = [fullFile];
                    if (string.IsNullOrWhiteSpace(socketPath))
                    {
                        if (!running)
                            mod = ResolveMod(modPath, fullFile);
                        else if (!string.IsNullOrWhiteSpace(modPath))
                            mod = ModRepo.Find(Path.GetFullPath(modPath));
                    }
                }
                else
                {
                    mod = !string.IsNullOrWhiteSpace(modPath)
                        ? ModRepo.Find(Path.GetFullPath(modPath))
                        : ModRepo.Find(Directory.GetCurrentDirectory());
                    files = DiscoverScenarioFiles(mod.Root);
                }

                ScenarioRunner runner;
                if (!string.IsNullOrWhiteSpace(socketPath))
                {
                    runner = new ScenarioRunner(async (_, _, opts, token) =>
                    {
                        var client = await LinkClient.ConnectAsync(socketPath, opts.RpcTimeout, token).ConfigureAwait(false);
                        return new SocketScenarioSession(client);
                    });
                }
                else
                {
                    var paths = GlobalOptions.Paths(args);
                    var config = GlobalOptions.Config();
                    var wantsJson = GlobalOptions.WantsJson(args);
                    runner = new ScenarioRunner(
                        HostEnvironment.Current,
                        config,
                        paths,
                        warn: msg =>
                        {
                            if (!wantsJson)
                                Console.Error.WriteLine($"warning: {msg}");
                        });
                }

                var reports = new List<ScenarioRunReport>(files.Count);
                foreach (var file in files)
                {
                    var report = await runner.RunFileAsync(file, mod, runOptions, ct).ConfigureAwait(false);
                    reports.Add(report);
                }

                if (reports.Count == 1)
                {
                    var report = reports[0];
                    var text = ScenarioAssertionEvaluator.FormatReport(report);
                    var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;

                    return reporter.Finish(
                        text,
                        new
                        {
                            report.ScenarioName,
                            report.SourcePath,
                            report.TotalWallSeconds,
                            report.SeedsRun,
                            report.SeedsPassed,
                            report.SeedsFailed,
                            report.Runs,
                        },
                        exitCode,
                        report.Error);
                }

                var allOk = reports.All(r => r.Ok);
                var passedCount = reports.Count(r => r.Ok);
                var totalWallSeconds = reports.Sum(r => r.TotalWallSeconds);
                var seedsRun = reports.Sum(r => r.SeedsRun);
                var seedsPassed = reports.Sum(r => r.SeedsPassed);
                var seedsFailed = reports.Sum(r => r.SeedsFailed);
                var status = allOk ? "PASS" : "FAIL";
                var summaryHeader = string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{status}] {passedCount}/{reports.Count} scenarios passed ({totalWallSeconds:F2}s)");
                var combinedText = summaryHeader + "\n\n" + string.Join(
                    "\n\n",
                    reports.Select(ScenarioAssertionEvaluator.FormatReport));
                var combinedError = allOk
                    ? null
                    : string.Join("; ", reports
                        .Where(r => !r.Ok)
                        .Select(r => string.IsNullOrWhiteSpace(r.Error)
                            ? $"{r.ScenarioName} failed"
                            : $"{r.ScenarioName}: {r.Error}"));

                return reporter.Finish(
                    combinedText,
                    new
                    {
                        ScenariosRun = reports.Count,
                        ScenariosPassed = passedCount,
                        ScenariosFailed = reports.Count - passedCount,
                        TotalWallSeconds = totalWallSeconds,
                        SeedsRun = seedsRun,
                        SeedsPassed = seedsPassed,
                        SeedsFailed = seedsFailed,
                        Scenarios = reports.Select(r => new
                        {
                            r.ScenarioName,
                            r.SourcePath,
                            r.Ok,
                            r.TotalWallSeconds,
                            r.SeedsRun,
                            r.SeedsPassed,
                            r.SeedsFailed,
                            r.Runs,
                            r.Error,
                        }).ToList(),
                    },
                    allOk ? ExitCodes.Success : ExitCodes.Failure,
                    combinedError);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return reporter.Error("Scenario run canceled.");
            }
            catch (OperationCanceledException e)
            {
                return reporter.Error($"Scenario run timed out: {e.Message}");
            }
            catch (TimeoutException e)
            {
                return reporter.Error(e.Message);
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                return reporter.Error(e.Message);
            }
        });

        return cmd;
    }

    private static IReadOnlyList<string> DiscoverScenarioFiles(string modRoot, string commandName = "run")
    {
        var scenariosDir = Path.Combine(modRoot, "Scenarios");
        if (!Directory.Exists(scenariosDir))
        {
            throw new SubcoreException(
                $"No scenario files found in '{scenariosDir}'. Create one or pass a scenario file path: subcore scenario {commandName} <file>.");
        }

        var files = Directory.EnumerateFiles(scenariosDir, "*.*", SearchOption.TopDirectoryOnly)
            .Where(path =>
            {
                var ext = Path.GetExtension(path);
                return ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".yml", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".json", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();

        if (files.Count == 0)
        {
            throw new SubcoreException(
                $"No scenario files found in '{scenariosDir}'. Create one or pass a scenario file path: subcore scenario {commandName} <file>.");
        }

        return files;
    }

    private static ModRepo ResolveMod(string? modPath, string scenarioFilePath)
    {
        if (!string.IsNullOrWhiteSpace(modPath))
            return ModRepo.Find(Path.GetFullPath(modPath));

        var scenarioDir = Path.GetDirectoryName(scenarioFilePath);
        if (!string.IsNullOrWhiteSpace(scenarioDir) && Directory.Exists(scenarioDir))
        {
            try
            {
                return ModRepo.Find(scenarioDir);
            }
            catch (SubcoreException)
            {
            }
        }

        return ModRepo.Find(Directory.GetCurrentDirectory());
    }

    private static IReadOnlyList<string>? ParseSeeds(string[]? rawSeeds)
    {
        if (rawSeeds is null || rawSeeds.Length == 0)
            return null;

        var seeds = new List<string>();
        foreach (var entry in rawSeeds)
        {
            foreach (var part in entry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length > 0)
                    seeds.Add(part);
            }
        }

        return seeds.Count > 0 ? seeds : null;
    }

    private sealed class SocketScenarioSession(LinkClient client) : IScenarioSession
    {
        public LinkClient Client { get; } = client;

        public (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts() =>
            (0, 0, []);

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }
}
