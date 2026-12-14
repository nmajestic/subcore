using Subcore.Core.Logs;
using Subcore.Link;

namespace Subcore.Core.Launch;

/// <summary>What a game's log says about how far loading has come.</summary>
/// <param name="readyMarker">The message that means loading is done.</param>
/// <param name="mods">The mods that have to be active.</param>
internal sealed class LoadProgress(string readyMarker, IReadOnlyList<string> mods)
{
    /// <summary>What went wrong, if something did. Then the game cannot get to a usable map, but it often stays open.</summary>
    public string? Problem { get; private set; }

    public DateTimeOffset? ReadyAt { get; private set; }

    public IReadOnlyList<string> ActiveMods { get; private set; } = [];

    /// <summary>Takes the next entry of the log. Only the first problem counts.</summary>
    public void Add(LogEntry entry)
    {
        if (Problem is not null)
            return;

        if (FatalProblem(entry) is { } problem)
            Problem = $"{problem}{(entry.Mods.Count == 0 ? "" : $" Most likely because of {entry.Mods[0]}.")}{LaunchException.LogSays}{entry.Message}";
        else if (entry.RawMessage.StartsWith(LinkMarkers.ActiveMods, StringComparison.Ordinal))
            SetActive(entry.RawMessage[LinkMarkers.ActiveMods.Length..].Split(','));
        else if (entry.RawMessage.StartsWith(readyMarker, StringComparison.Ordinal))
            ReadyAt ??= entry.Time;
    }

    private static string? FatalProblem(LogEntry entry) => entry switch
    {
        { Category: "Crash" } => "The game crashed.",
        { Message: var text } when text.Contains("Exception from asynchronous event") =>
            "A loading step failed, which leaves the game on an error screen.",
        { Message: var text } when text.Contains("Resetting mods config and trying again") =>
            "The mods failed to load, so the game turned them all off.",
        { Message: var text } when text.StartsWith("Reached max messages limit", StringComparison.Ordinal) =>
            "The game logged so much that it stopped logging, so Subcore cannot tell when it is ready.",
        _ => null,
    };

    private void SetActive(IReadOnlyList<string> active)
    {
        ActiveMods = active;
        var missing = mods.Except(active, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
            Problem = $"These mods did not load: {string.Join(", ", missing)}. The game's active mods are {string.Join(", ", active)}.";
    }
}
