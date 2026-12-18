using System.CommandLine;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Cli;

internal enum OutputMode
{
    Full,
    Compact,
    Json,
}

internal sealed record NextResult(string? Text, int ExitCode, string? Error = null);

internal sealed class Reporter(string? command, OutputMode mode, Action<JsonObject>? showJson = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> ReservedKeys = new(StringComparer.Ordinal)
    {
        "command",
        "ok",
        "error",
    };

    private readonly List<(StepResult Result, double Seconds)> _steps = [];
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly JsonObject _parts = [];

    /// <summary>The errors with a message for the user. Any other exception is a bug in Subcore.</summary>
    public static bool IsExpected(Exception e) => e is SubcoreException or IOException or UnauthorizedAccessException;

    public static Reporter For(ParseResult args, Action<JsonObject>? showJson = null)
    {
        var command = args.CommandResult.Command;
        return new Reporter(command is RootCommand ? null : command.Name, ModCommands.Mode(args), showJson);
    }

    public void SetPart(string name, object? details) => _parts[name] = JsonSerializer.SerializeToNode(details, Json);

    public int Run(Func<ModTasks> prepare, Func<ModTasks, IEnumerable<StepResult>> steps, Func<ModRepo, NextResult>? next = null)
    {
        try
        {
            var tasks = prepare();
            return Run(tasks, steps(tasks), next);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Finish(text: null, Details(mod: null), ExitCodes.Failure, e.Message);
        }
    }

    public int Error(string message, int exitCode = ExitCodes.Failure) => Finish(text: null, details: null, exitCode, message);

    public int Finish(string? text, object? details, int exitCode = ExitCodes.Success, string? error = null)
    {
        if (mode == OutputMode.Json)
        {
            var result = new JsonObject
            {
                ["command"] = command,
                ["ok"] = exitCode == ExitCodes.Success,
                ["error"] = error,
            };
            foreach (var (name, value) in JsonSerializer.SerializeToNode(details ?? new { }, Json)!.AsObject())
            {
                if (ReservedKeys.Contains(name))
                    continue;
                result.Add(name, value?.DeepClone());
            }
            foreach (var (name, value) in _parts)
            {
                if (ReservedKeys.Contains(name))
                    continue;
                result.Add(name, value?.DeepClone());
            }
            (showJson ?? (json => Console.WriteLine(json.ToJsonString(Json))))(result);
            return exitCode;
        }

        if (text is not null)
            Console.WriteLine(text);
        if (error is not null)
            Console.Error.WriteLine($"error: {error}");
        return exitCode;
    }

    private int Run(ModTasks tasks, IEnumerable<StepResult> steps, Func<ModRepo, NextResult>? next)
    {
        if (mode == OutputMode.Full)
            tasks.Starting += step => Console.WriteLine($"== {step}");

        var watch = Stopwatch.StartNew();
        foreach (var step in steps)
        {
            _steps.Add((step, Math.Round(watch.Elapsed.TotalSeconds, 1)));
            if (mode == OutputMode.Full)
                ShowStep(step);
            watch.Restart();
        }

        var failed = _steps.Where(step => step.Result.Failed).Select(step => step.Result.Name).ToList();
        var exitCode = failed.Count == 0 ? ExitCodes.Success
            : failed.Contains(ModTasks.BuildStep) ? ExitCodes.BuildFailed
            : ExitCodes.Failure;
        var summary = Summary(tasks.Mod, ok: failed.Count == 0);
        if (next is null || failed.Count > 0)
            return Finish(summary, Details(tasks.Mod), exitCode);

        // Now, because what comes next can take a while.
        if (mode != OutputMode.Json)
            Console.WriteLine(summary);
        var result = next(tasks.Mod);
        return Finish(result.Text, Details(tasks.Mod), result.ExitCode, result.Error);
    }

    private static void ShowStep(StepResult step)
    {
        if (step.Output is not null)
            Console.Error.WriteLine(step.Output);
        if (step.Status == StepStatus.Skipped)
            Console.WriteLine($"skipped: {step.Detail}");
        foreach (var warning in step.Warnings)
            Console.Error.WriteLine($"warning: {warning}");
    }

    private string Summary(ModRepo mod, bool ok)
    {
        var lines = new List<string>();
        if (mode == OutputMode.Compact)
        {
            foreach (var (step, _) in _steps)
            {
                if (step.Failed && step.Output is not null)
                    lines.Add(step.Output);
                foreach (var warning in step.Warnings)
                    Console.Error.WriteLine($"warning: {warning}");
            }
        }

        var steps = string.Join(", ", _steps.Where(step => ok || step.Result.Failed).Select(step => Describe(step.Result)));
        lines.Add($"{(ok ? "PASS" : "FAIL")} {command} {mod.FolderName}: {steps} ({_total.Elapsed.TotalSeconds:0.0}s)");
        return string.Join('\n', lines);
    }

    private static string Describe(StepResult step)
    {
        var name = step.Status == StepStatus.Skipped ? $"{step.Name} skipped" : step.Name;
        return step.Detail is null ? name : $"{name} ({step.Detail})";
    }

    private object Details(ModRepo? mod)
    {
        return new
        {
            Mod = mod is null ? null : new { mod.PackageId, mod.Version, Path = mod.Root },
            Steps = _steps.Select(step => new
            {
                step.Result.Name,
                Status = step.Result.Status.ToString().ToLowerInvariant(),
                step.Result.Detail,
                step.Result.Output,
                step.Result.Warnings,
                step.Seconds,
            }),
        };
    }
}
