using System.Collections;
using System.Runtime.InteropServices;
using System.Text;

namespace Subcore.Core.Launch;

/// <summary>
/// Starts a process that inherits nothing. <see cref="System.Diagnostics.Process"/> always lets the
/// child inherit, so the game would hold Subcore's output pipe open, and whoever reads that output
/// would wait until the game ends.
/// </summary>
internal static class WindowsProcess
{
    private const uint DetachedFromConsole = 0x00000008, UnicodeEnvironment = 0x00000400, NoWindow = 0x08000000;

    public static int Start(
        string file,
        IEnumerable<string> args,
        string workingDir,
        IReadOnlyDictionary<string, string> environment,
        bool noWindow)
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            variables[(string)entry.Key] = (string?)entry.Value ?? "";
        foreach (var (name, value) in environment)
            variables[name] = value;

        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        var block = Marshal.StringToHGlobalUni(EnvironmentBlock(variables));
        try
        {
            if (!CreateProcessW(
                    null,
                    new StringBuilder(CommandLine(file, args)),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    inheritHandles: false,
                    UnicodeEnvironment | (noWindow ? NoWindow : DetachedFromConsole),
                    block,
                    workingDir,
                    ref startup,
                    out var created))
            {
                throw new SubcoreException($"Could not start {file} in {workingDir}: {Marshal.GetLastPInvokeErrorMessage()}");
            }

            _ = CloseHandle(created.Thread);
            _ = CloseHandle(created.Process);
            return created.ProcessId;
        }
        finally
        {
            Marshal.FreeHGlobal(block);
        }
    }

    /// <summary>Quotes the arguments the way the C runtime and .NET split them again.</summary>
    internal static string CommandLine(string file, IEnumerable<string> args)
    {
        var line = new StringBuilder().Append('"').Append(file).Append('"');
        foreach (var arg in args)
        {
            line.Append(' ');
            if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
            {
                line.Append(arg);
                continue;
            }

            line.Append('"');
            var backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }

                // Backslashes only need escaping in front of a quote.
                line.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
                backslashes = 0;
            }

            line.Append('\\', backslashes * 2).Append('"');
        }

        return line.ToString();
    }

    /// <summary>Windows wants the variables sorted, each ended by a null, and one more null at the end.</summary>
    internal static string EnvironmentBlock(IReadOnlyDictionary<string, string> variables)
    {
        var block = new StringBuilder();
        foreach (var (name, value) in variables.OrderBy(variable => variable.Key, StringComparer.OrdinalIgnoreCase))
            block.Append(name).Append('=').Append(value).Append('\0');
        return block.Append('\0').ToString();
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? applicationName,
        StringBuilder commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        string currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }
}
