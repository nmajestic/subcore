using System.Diagnostics;
using System.Text;

namespace Subcore.Core.Build;

/// <param name="Output">Standard output and error together, or empty when they went to the console.</param>
public sealed record ToolResult(int ExitCode, string Output)
{
    public bool Failed => ExitCode != 0;
}

/// <summary>Runs command-line tools such as <c>dotnet</c>.</summary>
/// <param name="capture">Whether to collect a tool's output instead of showing it as it runs.</param>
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
        using var process = Process.Start(start)!;
        if (redirect)
        {
            process.OutputDataReceived += Collect;
            process.ErrorDataReceived += Collect;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        process.WaitForExit();
        return new ToolResult(process.ExitCode, output.ToString().Trim());

        void Collect(object sender, DataReceivedEventArgs e)
        {
            lock (output)
                output.AppendLine(e.Data);
        }
    }

    /// <summary>The full path of a tool on <c>PATH</c>, or null.</summary>
    public static string? Find(string tool)
    {
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, tool))
            .FirstOrDefault(File.Exists);
    }
}
