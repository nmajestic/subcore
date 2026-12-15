using Hex1b;
using Hex1b.Widgets;

namespace Subcore.Cli.Tui;

internal interface IConfigTuiTab
{
    string Id { get; }

    string Title { get; }

    Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate);
}

internal interface IModConfigTuiView
{
    Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate);
}

internal sealed record TuiSyncOutcome(bool Ok, string Summary, IReadOnlyList<string> Details);
