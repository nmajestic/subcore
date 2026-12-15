using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Subcore.Evals;

var hostOpt = new Option<string>("--host")
{
    Description = "Target agent CLI host: claude-code, antigravity-cli, or mock.",
    DefaultValueFactory = _ => "claude-code",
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
var selfTestOpt = new Option<bool>("--self-test")
{
    Description = "Validate evals/tasks.json, starting repos, and pre-fix verifier failures.",
};

var root = new RootCommand("Headless CLI evaluation harness and task verifier for Subcore.")
{
    hostOpt,
    modeOpt,
    tasksOpt,
    tasksFileOpt,
    outputDirOpt,
    subcoreBinOpt,
    maxParallelOpt,
    selfTestOpt,
};

root.SetAction(parseResult =>
{
    var repoRoot = EvalRunner.FindRepoRoot();

    if (parseResult.GetValue(selfTestOpt))
    {
        var selfResult = TaskVerifier.RunSelfTest(repoRoot);
        Console.WriteLine(JsonSerializer.Serialize(selfResult, EvalRunner.JsonOptions));
        return selfResult.Passed ? 0 : 1;
    }

    var host = parseResult.GetValue(hostOpt) ?? "claude-code";
    if (host is not ("claude-code" or "antigravity-cli" or "mock"))
    {
        Console.Error.WriteLine($"Error: unsupported --host '{host}'. Expected: claude-code, antigravity-cli, or mock.");
        return 2;
    }

    var mode = parseResult.GetValue(modeOpt) ?? "with-subcore";
    if (mode is not ("with-subcore" or "without-subcore" or "compare"))
    {
        Console.Error.WriteLine($"Error: unsupported --mode '{mode}'. Expected: with-subcore, without-subcore, or compare.");
        return 2;
    }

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
        parseResult.GetValue(maxParallelOpt));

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
