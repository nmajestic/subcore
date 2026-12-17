using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Subcore.Core.Build;

namespace Subcore.Core.Launch;

/// <summary>
/// Puts the window of a test game where it can be seen. The game does nothing while its window is
/// hidden, so it would never finish loading. Only the niri compositor can be asked to do this.
/// </summary>
internal sealed class GameWindow(int pid)
{
    // niri answers at once. A launch must not hang when it does not.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    private bool _shown;

    public static bool CanShow => ToolRunner.Find("niri") is not null && Environment.GetEnvironmentVariable("NIRI_SOCKET") is not null;

    public void Show()
    {
        if (_shown || Find() is not { } id)
            return;

        // niri scrolls tiled windows off the screen, but not floating ones.
        _shown = Niri("action", "move-window-to-floating", "--id", id) is not null && Niri("action", "focus-window", "--id", id) is not null;
    }

    private string? Find()
    {
        if (Niri("--json", "windows") is not { } json)
            return null;

        try
        {
            using var windows = JsonDocument.Parse(json);
            // By process and not by app_id, because the player's own game can be open too.
            return windows.RootElement.EnumerateArray()
                .Where(window => window.TryGetProperty("pid", out var owner) && owner.ValueKind == JsonValueKind.Number && owner.GetInt32() == pid)
                .Select(window => window.GetProperty("id").GetUInt64().ToString(CultureInfo.InvariantCulture))
                .FirstOrDefault();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    private static string? Niri(params string[] args)
    {
        try
        {
            using var niri = Process.Start(new ProcessStartInfo("niri", ["msg", .. args])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var output = new StringBuilder();
            niri.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                    output.AppendLine(e.Data);
            };
            niri.ErrorDataReceived += (_, _) => { }; // Read, so that niri never waits for it.
            niri.BeginOutputReadLine();
            niri.BeginErrorReadLine();
            if (niri.WaitForExit(Limit))
            {
                niri.WaitForExit(); // Drain async output readers.
                return niri.ExitCode == 0 ? output.ToString() : null;
            }

            niri.Kill(entireProcessTree: true);
            return null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or AggregateException)
        {
            return null;
        }
    }
}
