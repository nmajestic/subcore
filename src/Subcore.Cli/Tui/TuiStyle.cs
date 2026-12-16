using Hex1b;
using Hex1b.Theming;
using Hex1b.Widgets;

namespace Subcore.Cli.Tui;

internal static class TuiStyle
{
    private static readonly Hex1bColor Accent = Hex1bColor.FromRgb(236, 178, 92);
    private static readonly Hex1bColor Muted = Hex1bColor.FromRgb(140, 146, 156);
    private static readonly Hex1bColor Problem = Hex1bColor.FromRgb(240, 130, 110);
    private static readonly Hex1bColor OnAccent = Hex1bColor.FromRgb(20, 20, 24);

    public static Hex1bWidget Heading<TParent>(WidgetContext<TParent> ctx, Hex1bWidget content)
        where TParent : Hex1bWidget => Colored(ctx, content, Accent);

    public static Hex1bWidget Hint<TParent>(WidgetContext<TParent> ctx, string text)
        where TParent : Hex1bWidget => Colored(ctx, ctx.Text(text).Wrap(), Muted);

    public static Hex1bWidget HintLine<TParent>(WidgetContext<TParent> ctx, string text)
        where TParent : Hex1bWidget => Colored(ctx, ctx.Text(text).Ellipsis(), Muted);

    public static Hex1bWidget Warning<TParent>(WidgetContext<TParent> ctx, string text)
        where TParent : Hex1bWidget => Colored(ctx, ctx.Text(text).Wrap(), Problem);

    public static Hex1bWidget Selected<TParent>(WidgetContext<TParent> ctx, Hex1bWidget content)
        where TParent : Hex1bWidget =>
        ctx.ThemePanel(
            theme => theme
                .Set(GlobalTheme.ForegroundColor, OnAccent)
                .Set(GlobalTheme.BackgroundColor, Accent),
            content);

    private static Hex1bWidget Colored<TParent>(WidgetContext<TParent> ctx, Hex1bWidget content, Hex1bColor color)
        where TParent : Hex1bWidget =>
        ctx.ThemePanel(theme => theme.Set(GlobalTheme.ForegroundColor, color), content);
}
