using System.Diagnostics;
using System.Text.Json;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Cli;

internal enum OutputMode
{
    /// <summary>Tool output as it runs, with a heading per step.</summary>
    Full,

    /// <summary>One line when everything passes. Everything there is to know when something fails.</summary>
    Compact,

    /// <summary>One JSON object on standard output.</summary>
    Json,
}

/// <summary>Shows the steps of one command on one mod.</summary>
/// <param name="showJson">Takes the JSON object instead of standard output, for a command that runs on several mods.</param>
internal sealed class Reporter(string command, OutputMode mode, Action<object>? showJson = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<(StepResult Result, double Seconds)> _steps = [];
    private readonly Stopwatch _total = Stopwatch.StartNew();

    /// <summary>The errors with a message for the user. Any other exception is a bug in Subcore.</summary>
    public static bool IsExpected(Exception e) => e is SubcoreException or IOException or UnauthorizedAccessException;

    public static void WriteJson(object result) => Console.WriteLine(JsonSerializer.Serialize(result, Json));

    /// <summary>Runs the steps and shows them. Returns the exit code.</summary>
    public int Run(Func<ModTasks> prepare, Func<ModTasks, IEnumerable<StepResult>> steps)
    {
        try
        {
            var tasks = prepare();
            return Run(tasks, steps(tasks));
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Error(e.Message);
        }
    }

    /// <summary>Reports a problem that stopped the command, so JSON output is JSON even then.</summary>
    public int Error(string message)
    {
        if (mode == OutputMode.Json)
            ShowJson(mod: null, ok: false, message);
        else
            Console.Error.WriteLine($"error: {message}");
        return 1;
    }

    private int Run(ModTasks tasks, IEnumerable<StepResult> steps)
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

        var ok = !_steps.Exists(step => step.Result.Failed);
        if (mode == OutputMode.Json)
            ShowJson(tasks.Mod, ok, error: null);
        else
            ShowSummary(tasks.Mod, ok);
        return ok ? 0 : 1;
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

    private void ShowSummary(ModRepo mod, bool ok)
    {
        if (mode == OutputMode.Compact)
        {
            foreach (var (step, _) in _steps)
            {
                if (step.Failed && step.Output is not null)
                    Console.WriteLine(step.Output);
                foreach (var warning in step.Warnings)
                    Console.WriteLine($"warning: {warning}");
            }
        }

        var steps = string.Join(", ", _steps.Where(step => ok || step.Result.Failed).Select(step => Describe(step.Result)));
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {command} {mod.FolderName}: {steps} ({_total.Elapsed.TotalSeconds:0.0}s)");
    }

    private static string Describe(StepResult step)
    {
        var name = step.Status == StepStatus.Skipped ? $"{step.Name} skipped" : step.Name;
        return step.Detail is null ? name : $"{name} ({step.Detail})";
    }

    private void ShowJson(ModRepo? mod, bool ok, string? error)
    {
        (showJson ?? WriteJson)(new
        {
            Command = command,
            Mod = mod is null ? null : new { mod.PackageId, mod.Version, Path = mod.Root },
            Ok = ok,
            Error = error,
            Steps = _steps.Select(step => new
            {
                step.Result.Name,
                Status = step.Result.Status.ToString().ToLowerInvariant(),
                step.Result.Detail,
                step.Result.Output,
                step.Result.Warnings,
                step.Seconds,
            }),
        });
    }
}
