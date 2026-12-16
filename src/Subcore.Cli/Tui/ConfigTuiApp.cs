using Hex1b;
using Hex1b.Input;
using Hex1b.Tokens;
using Hex1b.Widgets;

namespace Subcore.Cli.Tui;

internal static class ConfigTuiApp
{
    private const string GlobalKeybindingHints =
        "Tab: Focus | Arrows: Navigate | 1-4: Tabs | s / Ctrl+S: Save | S: Save & Sync | q / Ctrl+Q: Quit";

    private const string ModKeybindingHints =
        "Tab: Focus | Arrows: Navigate | s / Ctrl+S: Save | S: Save & Sync AGENTS.md | q / Ctrl+Q: Quit";

    public static Func<IReadOnlyList<IConfigTuiTab>> DefaultTabsFactory { get; set; } = CreateDefaultTabs;

    public static Func<IModConfigTuiView> DefaultModViewFactory { get; set; } = CreateDefaultModView;

    public static int RunInteractive(
        ConfigTuiState state,
        IReadOnlyList<IConfigTuiTab>? tabs = null,
        IModConfigTuiView? modView = null)
    {
        RunInteractiveAsync(state, tabs, modView).GetAwaiter().GetResult();
        return ExitCodes.Success;
    }

    public static async Task RunInteractiveAsync(
        ConfigTuiState state,
        IReadOnlyList<IConfigTuiTab>? tabs = null,
        IModConfigTuiView? modView = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var resolvedTabs = tabs ?? DefaultTabsFactory();
        var resolvedModView = modView ?? DefaultModViewFactory();

        if (TryGetConsoleHeight() is { } consoleHeight)
            state.TerminalHeight = consoleHeight;

        await using var terminal = Hex1bTerminal.CreateBuilder()
            .AddWorkloadFilter(new TerminalResizeFilter(state))
            .WithHex1bApp(
                options => { options.EnableDefaultCtrlCExit = true; },
                app =>
                {
                    state.Invalidate = app.Invalidate;
                    return ctx => BuildRoot(ctx, state, app, resolvedTabs, resolvedModView);
                })
            .Build();

        await terminal.RunAsync(cancellationToken);
    }

    public static Hex1bTerminal BuildHeadlessTerminal(
        ConfigTuiState state,
        int width = 120,
        int height = 36,
        IReadOnlyList<IConfigTuiTab>? tabs = null,
        IModConfigTuiView? modView = null,
        HeadlessPresentationAdapter? presentation = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        var resolvedTabs = tabs ?? DefaultTabsFactory();
        var resolvedModView = modView ?? DefaultModViewFactory();

        state.TerminalHeight = presentation?.Height ?? height;

        var builder = Hex1bTerminal.CreateBuilder()
            .AddWorkloadFilter(new TerminalResizeFilter(state))
            .WithHex1bApp(
                options => { options.EnableDefaultCtrlCExit = true; },
                app =>
                {
                    state.Invalidate = app.Invalidate;
                    return ctx => BuildRoot(ctx, state, app, resolvedTabs, resolvedModView);
                });

        if (presentation is not null)
            builder = builder.WithPresentation(presentation);
        else
            builder = builder.WithHeadless().WithDimensions(width, height);

        return builder.Build();
    }

    internal static Hex1bWidget BuildRoot(
        RootContext ctx,
        ConfigTuiState state,
        Hex1bApp app,
        IReadOnlyList<IConfigTuiTab> tabs,
        IModConfigTuiView modView)
    {
        state.Invalidate = app.Invalidate;

        var title = state.IsModMode
            ? $"Subcore Mod Config — {state.ModName}"
            : "Subcore Config";
        var dirtyBadge = state.IsDirty ? " [unsaved]" : string.Empty;

        var root = ctx.VStack(v =>
        [
            BuildHeader(v, title, dirtyBadge, state.ActiveConfigPath),
            BuildMain(v, state, app, tabs, modView),
            BuildFooter(v, state),
        ]);

        return root.InputBindings(bindings =>
        {
            bindings.Ctrl().Key(Hex1bKey.S).Global().Action(e =>
            {
                if (state.ShowSyncModal)
                    return;

                if (state.ConfirmingDiscard)
                {
                    if (state.TrySave(out _))
                        app.RequestStop();
                    else
                        app.Invalidate();
                    return;
                }

                state.TrySave(out _);
                app.Invalidate();
            });

            bindings.Ctrl().Key(Hex1bKey.Q).Global().Action(e => RequestQuit(state, app));

            bindings.Shift().Key(Hex1bKey.S).Action(e =>
            {
                if (state.ShowSyncModal || state.ConfirmingDiscard)
                    return;

                state.TrySaveAndSync(out _);
                app.Invalidate();
            });

            bindings.Key(Hex1bKey.S).Action(e =>
            {
                if (state.ShowSyncModal)
                    return;

                if (state.ConfirmingDiscard)
                {
                    if (state.TrySave(out _))
                        app.RequestStop();
                    else
                        app.Invalidate();
                }
                else
                {
                    state.TrySave(out _);
                    app.Invalidate();
                }
            });

            bindings.Key(Hex1bKey.Q).Action(_ =>
            {
                if (state.ShowSyncModal)
                {
                    state.ShowSyncModal = false;
                    app.Invalidate();
                }
                else if (state.ConfirmingDiscard)
                {
                    state.ConfirmingDiscard = false;
                    app.Invalidate();
                }
                else
                {
                    RequestQuit(state, app);
                }
            });

            bindings.Key(Hex1bKey.Y).Action(_ =>
            {
                if (state.ConfirmingDiscard)
                    app.RequestStop();
            });

            bindings.Key(Hex1bKey.N).Action(_ =>
            {
                if (state.ConfirmingDiscard)
                {
                    state.ConfirmingDiscard = false;
                    app.Invalidate();
                }
            });

            bindings.Key(Hex1bKey.Escape).Action(_ =>
            {
                if (state.ConfirmingDiscard)
                {
                    state.ConfirmingDiscard = false;
                    app.Invalidate();
                }
                else if (state.ShowSyncModal)
                {
                    state.ShowSyncModal = false;
                    app.Invalidate();
                }
            });

            bindings.Key(Hex1bKey.D1).Action(_ => SelectTab(state, app, tabs, 0));
            bindings.Key(Hex1bKey.D2).Action(_ => SelectTab(state, app, tabs, 1));
            bindings.Key(Hex1bKey.D3).Action(_ => SelectTab(state, app, tabs, 2));
            bindings.Key(Hex1bKey.D4).Action(_ => SelectTab(state, app, tabs, 3));
        });
    }

    private static Hex1bWidget BuildHeader(
        WidgetContext<VStackWidget> v,
        string title,
        string dirtyBadge,
        string configPath)
    {
        return v.Border(b =>
        [
            b.HStack(h =>
            [
                h.Text($"{title}{dirtyBadge}"),
                h.Text(" | "),
                h.Text(configPath).FillWidth(),
            ]),
        ]).ContentHeight();
    }

    private static Hex1bWidget BuildMain(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        Hex1bApp app,
        IReadOnlyList<IConfigTuiTab> tabs,
        IModConfigTuiView modView)
    {
        if (state.ConfirmingDiscard)
            return BuildDiscardModal(v, state, app);

        if (state.ShowSyncModal && state.LastSyncOutcome is not null)
            return BuildSyncModal(v, state, app, state.LastSyncOutcome);

        if (state.IsModMode)
            return v.VStack(mv => [modView.Build(mv, state, app.Invalidate)]).FillHeight();

        var activeIndex = Math.Clamp(state.ActiveTabIndex, 0, Math.Max(0, tabs.Count - 1));
        return v.TabPanel(tp =>
            tabs.Select((tab, idx) =>
                tp.Tab(tab.Title, tv => [tab.Build(tv, state, app.Invalidate)])
                    .Selected(idx == activeIndex))
                .ToArray())
            .OnSelectionChanged(e =>
            {
                state.ActiveTabIndex = e.SelectedIndex;
                app.Invalidate();
            })
            .FillHeight();
    }

    private static Hex1bWidget BuildDiscardModal(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        Hex1bApp app)
    {
        return v.VStack(outer =>
        [
            outer.Text(string.Empty).FillHeight(),
            outer.HStack(row =>
            [
                row.Text(string.Empty).FillWidth(),
                row.Border(card =>
                [
                    card.Text("You have unsaved changes. Discard and quit?"),
                    card.Text(string.Empty),
                    card.HStack(actions =>
                    [
                        actions.Button("Discard & Quit (y)").OnClick(_ => app.RequestStop()),
                        actions.Text(" "),
                        actions.Button("Save & Quit (s)").OnClick(e =>
                        {
                            if (state.TrySave(out _))
                                app.RequestStop();
                            else
                                app.Invalidate();
                        }),
                        actions.Text(" "),
                        actions.Button("Cancel (Esc)").OnClick(_ =>
                        {
                            state.ConfirmingDiscard = false;
                            app.Invalidate();
                        }),
                    ]),
                ]).Title("Unsaved Changes").ContentHeight(),
                row.Text(string.Empty).FillWidth(),
            ]).ContentHeight(),
            outer.Text(string.Empty).FillHeight(),
        ]).FillHeight();
    }

    private static Hex1bWidget BuildSyncModal(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        Hex1bApp app,
        TuiSyncOutcome outcome)
    {
        return v.VStack(outer =>
        [
            outer.Text(string.Empty).FillHeight(),
            outer.HStack(row =>
            [
                row.Text(string.Empty).FillWidth(),
                row.Border(card =>
                [
                    card.Text(outcome.Summary),
                    card.Text(string.Empty),
                    .. outcome.Details.Select(detail => card.Text(detail)),
                    card.Text(string.Empty),
                    card.Button("Close (Enter / Esc)").OnClick(_ =>
                    {
                        state.ShowSyncModal = false;
                        app.Invalidate();
                    }),
                ]).Title(state.IsModMode ? "AGENTS.md Sync Summary" : "Host Sync Summary").ContentHeight(),
                row.Text(string.Empty).FillWidth(),
            ]).ContentHeight(),
            outer.Text(string.Empty).FillHeight(),
        ]).FillHeight();
    }

    private static Hex1bWidget BuildFooter(WidgetContext<VStackWidget> v, ConfigTuiState state)
    {
        var errors = state.ValidateDraft();
        string statusLine;
        if (errors.Count > 0)
        {
            statusLine = errors.Count == 1
                ? $"ERROR: {errors[0]}"
                : $"ERROR ({errors.Count}): {errors[0]}";
        }
        else if (state.StatusIsError && state.StatusMessage is not null)
        {
            statusLine = $"ERROR: {state.StatusMessage}";
        }
        else
        {
            statusLine = state.StatusMessage ?? (state.IsDirty ? "Unsaved changes" : "Ready");
        }

        return v.Border(b =>
        [
            b.Text(statusLine),
            b.Text(state.IsModMode ? ModKeybindingHints : GlobalKeybindingHints),
        ]).ContentHeight();
    }

    private static void RequestQuit(ConfigTuiState state, Hex1bApp app)
    {
        if (state.IsDirty && !state.ConfirmingDiscard)
        {
            state.ConfirmingDiscard = true;
            app.Invalidate();
        }
        else
        {
            app.RequestStop();
        }
    }

    private static void SelectTab(
        ConfigTuiState state,
        Hex1bApp app,
        IReadOnlyList<IConfigTuiTab> tabs,
        int index)
    {
        if (state.IsModMode || state.ConfirmingDiscard || state.ShowSyncModal)
            return;
        if (index < 0 || index >= tabs.Count)
            return;

        state.ActiveTabIndex = index;
        app.Invalidate();
    }

    public static IReadOnlyList<IConfigTuiTab> CreateDefaultTabs() =>
    [
        new ModelRolesTab(),
        new PathsTab(),
        new TestProfilesTab(),
        new AiHostsTab(),
    ];

    public static IModConfigTuiView CreateDefaultModView() => new ModConfigTuiView();

    private static int? TryGetConsoleHeight()
    {
        try
        {
            var height = Console.WindowHeight;
            return height > 0 ? height : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private sealed class TerminalResizeFilter(ConfigTuiState state) : IHex1bTerminalWorkloadFilter
    {
        public ValueTask OnSessionStartAsync(int width, int height, DateTimeOffset timestamp, CancellationToken ct)
        {
            UpdateHeight(height);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnOutputAsync(IReadOnlyList<AnsiToken> tokens, TimeSpan elapsed, CancellationToken ct) =>
            ValueTask.CompletedTask;

        public ValueTask OnFrameCompleteAsync(TimeSpan elapsed, CancellationToken ct) =>
            ValueTask.CompletedTask;

        public ValueTask OnInputAsync(IReadOnlyList<AnsiToken> tokens, TimeSpan elapsed, CancellationToken ct) =>
            ValueTask.CompletedTask;

        public ValueTask OnResizeAsync(int width, int height, TimeSpan elapsed, CancellationToken ct)
        {
            UpdateHeight(height);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnSessionEndAsync(TimeSpan elapsed, CancellationToken ct) =>
            ValueTask.CompletedTask;

        private void UpdateHeight(int height)
        {
            if (height <= 0 || state.TerminalHeight == height)
                return;

            state.TerminalHeight = height;
            state.Invalidate?.Invoke();
        }
    }
}
