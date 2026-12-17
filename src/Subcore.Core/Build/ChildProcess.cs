using System.Diagnostics;

namespace Subcore.Core.Build;

internal static class ChildProcess
{
    /// <summary>
    /// Starts a tool that must not read this process's input. The MCP server always has a read pending
    /// on its input pipe, and on Windows a child that inherits the pipe hangs at startup until that
    /// read ends.
    /// </summary>
    public static Process? StartWithoutInput(ProcessStartInfo startInfo)
    {
        startInfo.RedirectStandardInput = true;
        var process = Process.Start(startInfo);
        process?.StandardInput.Close();
        return process;
    }
}
