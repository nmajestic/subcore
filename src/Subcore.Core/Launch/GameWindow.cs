using System.Globalization;
using System.Text.Json;
using Subcore.Core.Build;

namespace Subcore.Core.Launch;

/// <summary>
/// Puts the window of a test game where it can be seen. The game does nothing while its window is
/// hidden, so it would never finish loading. Only the niri compositor can be asked to do this.
/// </summary>
internal sealed class GameWindow(int pid)
{
    private static readonly ToolRunner Tools = new(capture: true);

    private bool _shown;

    public static bool CanShow => ToolRunner.Find("niri") is not null && Environment.GetEnvironmentVariable("NIRI_SOCKET") is not null;

    /// <summary>Shows the window once it exists. Call this until the game is ready.</summary>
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

        using var windows = JsonDocument.Parse(json);
        // By process and not by app_id, because the player's own game can be open too.
        return windows.RootElement.EnumerateArray()
            .Where(window => window.TryGetProperty("pid", out var owner) && owner.ValueKind == JsonValueKind.Number && owner.GetInt32() == pid)
            .Select(window => window.GetProperty("id").GetUInt64().ToString(CultureInfo.InvariantCulture))
            .FirstOrDefault();
    }

    /// <summary>Null when it fails.</summary>
    private static string? Niri(params string[] args) =>
        Tools.Run("niri", ["msg", .. args], "/") is { Failed: false, Output: var output } ? output : null;
}
