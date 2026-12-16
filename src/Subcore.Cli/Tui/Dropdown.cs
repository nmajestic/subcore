using Hex1b;
using Hex1b.Events;
using Hex1b.Input;
using Hex1b.Widgets;

namespace Subcore.Cli.Tui;

/// <summary>A dropdown row. Rows without <paramref name="Pick"/> are group headings.</summary>
internal sealed record DropdownOption(string Label, Action? Pick, string Detail = "", bool IsCurrent = false)
{
    /// <summary>Stays listed whatever is typed in the filter box.</summary>
    public bool AlwaysShown { get; init; }

    public static DropdownOption Heading(string label) => new(label, Pick: null);
}

/// <summary>
/// A button that opens a list. Unlike Hex1b's Picker, it keeps no selection of its own: the label
/// always shows the value the caller passes in, so it cannot go stale when the value changes elsewhere.
/// </summary>
internal static class Dropdown
{
    private const int FilterThreshold = 10;
    private const int MaxListHeight = 14;
    private const int MinWidth = 24;

    public static Hex1bWidget Build<TParent>(
        WidgetContext<TParent> ctx,
        string label,
        Func<IReadOnlyList<DropdownOption>> options,
        Action invalidate)
        where TParent : Hex1bWidget =>
        ctx.Button($"{label} ▼").OnClick(e => Open(ctx, e, options(), invalidate));

    private static void Open<TParent>(
        WidgetContext<TParent> ctx,
        ButtonClickedEventArgs e,
        IReadOnlyList<DropdownOption> options,
        Action invalidate)
        where TParent : Hex1bWidget
    {
        var popups = e.Context.Popups;
        var menu = new Menu<TParent>(ctx, options, RoomFor(e.Node), e.Context, invalidate);
        popups.PushAnchored(e.Node, AnchorPosition.Below, menu.Build, e.Node);
        invalidate();
    }

    private static (int Width, int Height) RoomFor(Hex1bNode anchor)
    {
        var root = anchor;
        while (root.Parent is { } parent)
            root = parent;

        var below = root.Bounds.Height - anchor.Bounds.Y - anchor.Bounds.Height;
        return (root.Bounds.Width, Math.Max(below, anchor.Bounds.Y));
    }

    private sealed class Menu<TParent>
        where TParent : Hex1bWidget
    {
        private readonly WidgetContext<TParent> _ctx;
        private readonly IReadOnlyList<DropdownOption> _options;
        private readonly InputBindingActionContext _input;
        private readonly Action _invalidate;
        private readonly TextBoxState _filter = new();
        private readonly bool _canFilter;
        private readonly int _width;
        private readonly int _labelWidth;
        private readonly int _maxListHeight;
        private IReadOnlyList<DropdownOption> _shown;
        private int _cursor;
        private int _framesUntilFocus = 2;

        public Menu(
            WidgetContext<TParent> ctx,
            IReadOnlyList<DropdownOption> options,
            (int Width, int Height) room,
            InputBindingActionContext input,
            Action invalidate)
        {
            _ctx = ctx;
            _options = options;
            _input = input;
            _invalidate = invalidate;
            _canFilter = options.Count > FilterThreshold;
            _maxListHeight = Math.Clamp(room.Height - (_canFilter ? 3 : 2), 3, MaxListHeight);
            _labelWidth = options.Max(o => o.Label.Length) + 4;
            var detailWidth = options.Max(o => o.Detail.Length);
            _width = Math.Clamp(_labelWidth + detailWidth + 1, MinWidth, Math.Max(MinWidth, room.Width - 6));
            _shown = options;
            _cursor = Math.Max(0, options.ToList().FindIndex(o => o.IsCurrent && o.Pick is not null));
            if (_shown[_cursor].Pick is null)
                Move(1);
        }

        public Hex1bWidget Build()
        {
            FocusFilter();
            var listHeight = Math.Min(_shown.Count, _maxListHeight);
            Hex1bWidget list = _ctx.List(_shown)
                .FocusedIndex(_cursor)
                .ItemTemplate(BuildRow)
                .OnFocusChanged(e => MoveTo(e.FocusedIndex))
                .OnItemActivated(e => Pick(e.ActivatedIndex))
                .FixedHeight(listHeight);

            return _ctx.Border(b => _canFilter ? [BuildFilter(b), list] : [list])
                .FixedWidth(_width + 2)
                .FixedHeight(listHeight + (_canFilter ? 3 : 2));
        }

        /// <summary>Hex1b focuses a new list by itself, so move focus to the filter box one frame later.</summary>
        private void FocusFilter()
        {
            if (!_canFilter || _framesUntilFocus == 0)
                return;

            _framesUntilFocus--;
            if (_framesUntilFocus > 0)
                _invalidate();
            else if (_input.Focusables.OfType<TextBoxNode>().LastOrDefault() is { } filter)
                _input.Focus(filter);
        }

        private Hex1bWidget BuildFilter(WidgetContext<VStackWidget> ctx) =>
            ctx.HStack(h =>
            [
                h.Text(" Find: "),
                h.TextBox().State(_filter)
                    .OnTextChanged(e => ApplyFilter(e.NewText))
                    .OnSubmit(_ => Pick(_cursor))
                    .InputBindings(b =>
                    {
                        b.Key(Hex1bKey.DownArrow).Action(_ => Step(1));
                        b.Key(Hex1bKey.UpArrow).Action(_ => Step(-1));
                        b.Key(Hex1bKey.PageDown).Action(_ => Step(_maxListHeight));
                        b.Key(Hex1bKey.PageUp).Action(_ => Step(-_maxListHeight));
                    })
                    .FillWidth(),
            ]).ContentHeight();

        private Hex1bWidget BuildRow(ListItemContext<DropdownOption> row)
        {
            var option = row.Item;
            if (option.Pick is null)
                return TuiStyle.Heading(_ctx, _ctx.Text($" {option.Label}"));

            var marker = option.IsCurrent ? "●" : " ";
            Hex1bWidget content = _ctx.HStack(h =>
            [
                h.Text($" {marker} {option.Label}").Ellipsis().FixedWidth(Math.Min(_labelWidth, _width)),
                h.Text(option.Detail).Ellipsis().FillWidth(),
            ]);
            return row.Index == _cursor ? TuiStyle.Selected(_ctx, content) : content;
        }

        private void ApplyFilter(string text)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var matches = new List<DropdownOption>();
            DropdownOption? heading = null;
            foreach (var option in _options)
            {
                if (option.Pick is null)
                {
                    heading = option;
                    continue;
                }

                var searched = $"{heading?.Label} {option.Label} {option.Detail}";
                if (!option.AlwaysShown && !words.All(w => searched.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (heading is not null && !matches.Contains(heading))
                    matches.Add(heading);
                matches.Add(option);
            }

            _shown = matches.Count > 0 ? matches : [DropdownOption.Heading("Nothing matches")];
            _cursor = Math.Max(0, matches.FindIndex(o => o.Pick is not null));
            _invalidate();
        }

        private void Step(int delta)
        {
            Move(delta);
            _invalidate();
        }

        /// <summary>Moves the cursor, skipping headings. Stays put when there is nothing to land on.</summary>
        private void Move(int delta)
        {
            var direction = Math.Sign(delta);
            for (var i = Math.Clamp(_cursor + delta, 0, _shown.Count - 1); i >= 0 && i < _shown.Count; i += direction)
            {
                if (_shown[i].Pick is null)
                    continue;

                _cursor = i;
                return;
            }
        }

        private void MoveTo(int index)
        {
            if (index == _cursor || index < 0 || index >= _shown.Count)
                return;

            Step(index - _cursor);
        }

        private void Pick(int index)
        {
            if (index < 0 || index >= _shown.Count || _shown[index].Pick is not { } pick)
                return;

            _input.Popups.Pop();
            pick();
            _invalidate();
        }
    }
}
