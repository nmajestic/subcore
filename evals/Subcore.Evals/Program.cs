using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Subcore.Evals;

var hostOpt = new Option<string>("--host")
{
    Description = "Target agent CLI host: claude-code, antigravity-cli, t3-code, or mock.",
    DefaultValueFactory = _ => "claude-code",
};
var providerOpt = new Option<string?>("--provider")
{
    Description = "Provider instance id for t3-code (e.g. antigravity, claudeAgent, codex). Must be paired with --model.",
};
var modelOpt = new Option<string?>("--model")
{
    Description = "Model slug for t3-code. Must be paired with --provider.",
};
var worktreeOpt = new Option<string?>("--worktree")
{
    Description = "Optional base git ref for t3-code --worktree isolation.",
};
var modeOpt = new Option<string>("--mode")
{
    Description = "Evaluation mode: with-subcore, without-subcore, or compare.",
    DefaultValueFactory = _ => "with-subcore",
};
var tasksOpt = new Option<string?>("--tasks")
{
    Description = "Comma-separated list of task IDs to run (defaults to all tasks).",
};
var tasksFileOpt = new Option<string?>("--tasks-file")
{
    Description = "Path to tasks.json (default: evals/tasks.json).",
};
var outputDirOpt = new Option<string?>("--output-dir")
{
    Description = "Directory for results.json, results.md, and transcripts.",
};
var subcoreBinOpt = new Option<string?>("--subcore-bin")
{
    Description = "Optional path to subcore CLI binary passed to verifier.",
};
var maxParallelOpt = new Option<int>("--max-parallel")
{
    Description = "Maximum parallel task executions.",
    DefaultValueFactory = _ => 1,
};
var trialsOpt = new Option<int>("--trials")
{
    Description = "Number of trials per (task, mode) pair for pass@k estimation.",
    DefaultValueFactory = _ => 1,
};
var includeGameOpt = new Option<bool>("--include-game")
{
    Description = "Include requires_game live-game tasks (requires a RimWorld 1.7 install; runs silently with volumeMaster=0).",
};
var selfTestOpt = new Option<bool>("--self-test")
{
    Description = "Validate evals/tasks.json, starting repos, pre-fix failures, golden positives, and adversarial negatives.",
};

var root = new RootCommand("Headless CLI evaluation harness and task verifier for Subcore.")
{
    hostOpt,
    providerOpt,
    modelOpt,
    worktreeOpt,
    modeOpt,
    tasksOpt,
    tasksFileOpt,
    outputDirOpt,
    subcoreBinOpt,
    maxParallelOpt,
    trialsOpt,
    includeGameOpt,
    selfTestOpt,
};

root.SetAction(parseResult =>
{
    var repoRoot = EvalRunner.FindRepoRoot();

    if (parseResult.GetValue(selfTestOpt))
    {
        var selfResult = TaskVerifier.RunSelfTest(repoRoot);
        var allChecks = selfResult.Checks.Concat(EvalRunner.RunT3SelfTests()).ToList();
        var combined = new TaskVerificationResult(selfResult.Task, allChecks.All(c => c.Passed), allChecks);
        Console.WriteLine(JsonSerializer.Serialize(combined, EvalRunner.JsonOptions));
        return combined.Passed ? 0 : 1;
    }

    var host = EvalRunner.NormalizeHostName(parseResult.GetValue(hostOpt) ?? "claude-code");
    if (host is not ("claude-code" or "antigravity-cli" or "t3-code" or "mock"))
    {
        Console.Error.WriteLine($"Error: unsupported --host '{host}'. Expected: claude-code, antigravity-cli, t3-code, or mock.");
        return 2;
    }

    var provider = parseResult.GetValue(providerOpt);
    var model = parseResult.GetValue(modelOpt);
    if (!string.IsNullOrWhiteSpace(provider) != !string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("Error: --provider and --model must be passed together.");
        return 2;
    }

    var worktree = parseResult.GetValue(worktreeOpt);

    var mode = parseResult.GetValue(modeOpt) ?? "with-subcore";
    if (mode is not ("with-subcore" or "without-subcore" or "compare"))
    {
        Console.Error.WriteLine($"Error: unsupported --mode '{mode}'. Expected: with-subcore, without-subcore, or compare.");
        return 2;
    }

    var trials = parseResult.GetValue(trialsOpt);
    if (trials < 1)
    {
        Console.Error.WriteLine($"Error: --trials must be >= 1 (got {trials}).");
        return 2;
    }

    var includeGame = parseResult.GetValue(includeGameOpt);

    var tasksFilePath = parseResult.GetValue(tasksFileOpt) ?? Path.Combine(repoRoot, "evals", "tasks.json");
    if (!File.Exists(tasksFilePath))
    {
        Console.Error.WriteLine($"Error: tasks file not found: {tasksFilePath}");
        return 2;
    }

    var suite = EvalRunner.LoadTasksFile(tasksFilePath);
    var selectedTasks = suite.Tasks.ToList();
    var tasksCsv = parseResult.GetValue(tasksOpt);
    if (!string.IsNullOrWhiteSpace(tasksCsv))
    {
        var requested = tasksCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        selectedTasks = selectedTasks.Where(t => requested.Contains(t.Id)).ToList();
        var missing = requested.Except(selectedTasks.Select(t => t.Id), StringComparer.Ordinal).OrderBy(x => x).ToList();
        if (missing.Count > 0)
        {
            Console.Error.WriteLine($"Error: unknown task ID(s): {string.Join(", ", missing)}");
            return 2;
        }
    }

    if (selectedTasks.Count == 0)
    {
        Console.Error.WriteLine("Error: no tasks selected.");
        return 2;
    }

    var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
    var outputDir = parseResult.GetValue(outputDirOpt)
        ?? Path.Combine(repoRoot, "evals", "results", timestamp);

    var (jsonPath, mdPath) = EvalRunner.RunSuite(
        selectedTasks,
        host,
        mode,
        tasksFilePath,
        repoRoot,
        outputDir,
        parseResult.GetValue(subcoreBinOpt),
        parseResult.GetValue(maxParallelOpt),
        provider,
        model,
        worktree,
        trials: trials,
        includeGame: includeGame);

    Console.WriteLine($"Wrote {jsonPath}");
    Console.WriteLine($"Wrote {mdPath}");
    return 0;
});

var verifyTaskOpt = new Option<string?>("--task") { Description = "Task ID to verify (e.g. 01-beginner-food-item)." };
var verifyWorkdirOpt = new Option<string?>("--workdir") { Description = "Path to the mod working directory to verify." };
var verifySubcoreOpt = new Option<string?>("--subcore") { Description = "Optional path to subcore CLI binary." };
var verifySelfTestOpt = new Option<bool>("--self-test") { Description = "Run verifier self-test suite." };

var verifyCommand = new Command("verify", "Verify a single eval task workspace or run verifier self-tests.")
{
    verifyTaskOpt,
    verifyWorkdirOpt,
    verifySubcoreOpt,
    verifySelfTestOpt,
};

verifyCommand.SetAction(parseResult =>
{
    var repoRoot = EvalRunner.FindRepoRoot();
    TaskVerificationResult result;
    if (parseResult.GetValue(verifySelfTestOpt))
    {
        result = TaskVerifier.RunSelfTest(repoRoot);
    }
    else
    {
        var taskId = parseResult.GetValue(verifyTaskOpt);
        var workdir = parseResult.GetValue(verifyWorkdirOpt);
        if (string.IsNullOrWhiteSpace(taskId) || string.IsNullOrWhiteSpace(workdir))
        {
            Console.Error.WriteLine("Error: --task and --workdir are required unless --self-test is set.");
            return 2;
        }

        result = TaskVerifier.VerifyTask(taskId, workdir, parseResult.GetValue(verifySubcoreOpt));
    }

    Console.WriteLine(JsonSerializer.Serialize(result, EvalRunner.JsonOptions));
    return result.Passed ? 0 : 1;
});

root.Subcommands.Add(verifyCommand);
return root.Parse(args).Invoke();
