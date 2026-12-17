using Hex1b.Widgets;

namespace Subcore.Cli.Tui;

internal static class TuiHelpers
{
    public static void SetTextBoxState(TextBoxState state, string value)
    {
        state.Text = value;
        state.ClearSelection();
        state.CursorPosition = value.Length;
    }
}
