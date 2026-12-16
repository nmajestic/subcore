using Hex1b;
using Hex1b.Widgets;
using Subcore.Core.Configuration;

namespace Subcore.Cli.Tui;

internal static class ParallelDropdown
{
    private static readonly int[] Limits = [2, 3, 4, 6, 8, 12, 16];

    public static string Describe(ResolvedParallelWork parallel) =>
        parallel.Enabled ? $"Up to {parallel.MaxAgents} at once" : "Off";

    /// <param name="inherited">The global setting, when a mod can follow it. Null on the global screen.</param>
    public static Hex1bWidget Build<TParent>(
        WidgetContext<TParent> ctx,
        ParallelConfig? current,
        ResolvedParallelWork? inherited,
        Action<ParallelConfig?> pick,
        Action invalidate)
        where TParent : Hex1bWidget
    {
        var resolved = new ResolvedParallelWork(
            current?.Enabled ?? inherited?.Enabled ?? false,
            current?.MaxAgents ?? inherited?.MaxAgents ?? ParallelWork.DefaultMaxAgents);
        var followsGlobal = inherited is not null && current is null;

        return Dropdown.Build(
            ctx,
            followsGlobal ? $"Same as global ({Describe(resolved).ToLowerInvariant()})" : Describe(resolved),
            () =>
            [
                .. inherited is null
                    ? Array.Empty<DropdownOption>()
                    : [new DropdownOption("Same as global", () => pick(null), Describe(inherited).ToLowerInvariant(), followsGlobal)],
                new DropdownOption(
                    "Off",
                    () => pick(new ParallelConfig { Enabled = false, MaxAgents = current?.MaxAgents }),
                    "one subagent at a time",
                    !followsGlobal && !resolved.Enabled),
                .. Limits.Append(resolved.MaxAgents).Distinct().Order().Select(limit => new DropdownOption(
                    $"Up to {limit} at once",
                    () => pick(new ParallelConfig { Enabled = true, MaxAgents = limit }),
                    limit == ParallelWork.DefaultMaxAgents ? "recommended" : string.Empty,
                    !followsGlobal && resolved.Enabled && resolved.MaxAgents == limit)),
            ],
            invalidate);
    }
}
