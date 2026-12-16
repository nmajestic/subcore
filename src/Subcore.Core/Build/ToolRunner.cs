using System.Diagnostics;
using System.Text;
using Subcore.Core.Configuration;

namespace Subcore.Core.Build;

public sealed record ToolResult(int ExitCode, string Output, string StandardOutput = "")
{
    public bool Failed => ExitCode != 0;
}

public sealed class ToolRunner(bool capture)
{
    // `dotnet run` and `dotnet test` set these for their children. They would point a nested
    // build at Subcore's SDK instead of the one the mod's global.json asks for.
    private static readonly string[] SdkVariables =
        ["MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly"];

    public bool Captures => capture;

    public ToolResult Run(string tool, IEnumerable<string> args, string workingDir, bool alwaysCapture = false)
    {
        var redirect = capture || alwaysCapture;
        var start = new ProcessStartInfo(tool, args)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
        };
        foreach (var variable in SdkVariables)
            start.Environment.Remove(variable);

        var output = new StringBuilder();
        var stdout = new StringBuilder();
        using var process = Process.Start(start)!;
        if (redirect)
        {
            process.OutputDataReceived += (_, e) => Collect(e.Data, isStdout: true);
            process.ErrorDataReceived += (_, e) => Collect(e.Data, isStdout: false);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        process.WaitForExit();
        return new ToolResult(process.ExitCode, output.ToString().Trim(), stdout.ToString().Trim());

        void Collect(string? line, bool isStdout)
        {
            if (line is null)
                return;

            lock (output)
            {
                output.AppendLine(line);
                if (isStdout)
                    stdout.AppendLine(line);
            }
        }
    }

    public static string? Find(string tool)
    {
        var host = HostEnvironment.Current;
        var dirs = PlatformPaths.SplitPathList(host.Variable("PATH"), host.IsWindows);
        return PlatformPaths.FindCommand(tool, dirs, host);
    }
}
