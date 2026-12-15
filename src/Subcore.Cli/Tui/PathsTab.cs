using Hex1b;
using Hex1b.Input;
using Hex1b.Widgets;
using Subcore.Core.Configuration;

namespace Subcore.Cli.Tui;

internal sealed class PathsTab : IConfigTuiTab
{
    private readonly TextBoxState _pathInputState = new();
    private bool _pathInputInitialized;
    private string? _lastSyncedPathKey;
    private string? _lastSyncedConfiguredValue;
    private int _selectedPathIndex;
    private int _selectedIgnoreIndex;
    private readonly TextBoxState _newIgnoreState = new();

    public string Id => "paths";

    public string Title => "Paths";

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        var diagnostics = ConfigPathDiagnostics.InspectPaths(state.Host, state.DraftConfig);
        if (diagnostics.Count == 0)
            return ctx.VStack(v => [v.Text("No path diagnostics available.")]).FillHeight();

        _selectedPathIndex = Math.Clamp(_selectedPathIndex, 0, diagnostics.Count - 1);
        var selected = diagnostics[_selectedPathIndex];

        var ignored = state.DraftConfig.IgnoreProjects;
        if (ignored.Count == 0)
            _selectedIgnoreIndex = 0;
        else
            _selectedIgnoreIndex = Math.Clamp(_selectedIgnoreIndex, 0, ignored.Count - 1);

        return ctx.HStack(h =>
        [
            BuildLeftPane(h, diagnostics, selected, state, invalidate),
            BuildRightPane(h, selected, ignored, state, invalidate),
        ]).FillHeight();
    }

    private Hex1bWidget BuildLeftPane(
        WidgetContext<HStackWidget> h,
        IReadOnlyList<PathFieldDiagnostic> diagnostics,
        PathFieldDiagnostic selected,
        ConfigTuiState state,
        Action invalidate)
    {
        var listItems = diagnostics
            .Select(d => $"{d.Key,-14} [{d.Badge}] {d.SourceLabel}")
            .ToArray();

        return h.VStack(left =>
        [
            left.Border(b =>
            [
                b.List(listItems)
                    .FocusedIndex(_selectedPathIndex)
                    .OnSelectionChanged(e =>
                    {
                        _selectedPathIndex = Math.Clamp(e.SelectedIndex, 0, diagnostics.Count - 1);
                        invalidate();
                    })
                    .InputBindings(bindings =>
                    {
                        bindings.Key(Hex1bKey.R).Action(_ =>
                        {
                            var current = diagnostics[Math.Clamp(_selectedPathIndex, 0, diagnostics.Count - 1)];
                            ResetPathField(state, current, invalidate);
                        });
                    })
                    .FillHeight(),
            ]).Title($"Paths ({diagnostics.Count}) — r: Reset").FillHeight(),
            left.Border(b => BuildSummaryLines(b, selected)).Title($"Details: {selected.Label}").ContentHeight(),
        ]).FillWidth(1).FillHeight();
    }

    private static Hex1bWidget[] BuildSummaryLines(
        WidgetContext<VStackWidget> b,
        PathFieldDiagnostic selected)
    {
        var lines = new List<Hex1bWidget>
        {
            b.Text($"Key: {selected.Key} | Source: {selected.SourceLabel}"),
            b.Text($"Validation: [{selected.Badge}]"),
            b.Text($"Resolved: {selected.ResolvedPath ?? "(not set)"}"),
        };

        if (selected.RimWorldVersion is not null)
        {
            var buildText = selected.SteamBuild is not null
                ? $"RimWorld {selected.RimWorldVersion} (Steam build {selected.SteamBuild})"
                : $"RimWorld {selected.RimWorldVersion}";
            lines.Add(b.Text(buildText));
        }
        else if (!string.IsNullOrWhiteSpace(selected.Detail))
        {
            lines.Add(b.Text(selected.Detail));
        }

        if (selected.Warnings is { Count: > 0 })
        {
            foreach (var warning in selected.Warnings)
                lines.Add(b.Text($"Warning: {warning}"));
        }

        return [.. lines];
    }

    private Hex1bWidget BuildRightPane(
        WidgetContext<HStackWidget> h,
        PathFieldDiagnostic selected,
        IReadOnlyList<string> ignored,
        ConfigTuiState state,
        Action invalidate)
    {
        var configuredValue = GetConfiguredValue(state.DraftConfig, selected.Key);
        SyncPathInput(selected.Key, configuredValue);

        return h.VStack(right =>
        [
            right.Border(b =>
            [
                b.Text($"Editing {selected.Label} ({selected.Key})"),
                b.Text($"Source: {selected.SourceLabel} | Status: [{selected.Badge}]"),
                b.Text($"Preview: {selected.ResolvedPath ?? "(not set)"}"),
                b.Text("Configured value (leave blank for auto-detect):"),
                b.HStack(row =>
                [
                    row.TextBox()
                        .State(_pathInputState)
                        .OnTextChanged(e =>
                        {
                            var normalized = NormalizeNullablePath(e.NewText);
                            _lastSyncedPathKey = selected.Key;
                            _lastSyncedConfiguredValue = normalized;
                            state.UpdateGlobal(c => SetPathValue(c, selected.Key, normalized));
                            invalidate();
                        })
                        .FillWidth(),
                    row.Text(" "),
                    row.Button("Reset").OnClick(_ => ResetPathField(state, selected, invalidate)),
                ]).ContentHeight(),
            ]).Title("Path Editor").ContentHeight(),
            BuildIgnoreProjectsSection(right, ignored, state, invalidate),
        ]).FillWidth(1).FillHeight();
    }

    private Hex1bWidget BuildIgnoreProjectsSection(
        WidgetContext<VStackWidget> right,
        IReadOnlyList<string> ignored,
        ConfigTuiState state,
        Action invalidate)
    {
        var ignoreItems = ignored.Count > 0
            ? ignored.ToArray()
            : ["(no ignored projects)"];

        return right.Border(b =>
        [
            b.Text("Folder names excluded from project discovery:"),
            b.List(ignoreItems)
                .FocusedIndex(_selectedIgnoreIndex)
                .OnSelectionChanged(e =>
                {
                    if (ignored.Count > 0)
                    {
                        _selectedIgnoreIndex = Math.Clamp(e.SelectedIndex, 0, ignored.Count - 1);
                        invalidate();
                    }
                })
                .FillHeight(),
            b.HStack(actions =>
            [
                actions.Button("Remove").OnClick(_ =>
                {
                    if (ignored.Count == 0)
                        return;

                    var index = Math.Clamp(_selectedIgnoreIndex, 0, ignored.Count - 1);
                    var removed = ignored[index];
                    state.UpdateGlobal(c =>
                    {
                        var next = c.IgnoreProjects.Where((_, i) => i != index).ToArray();
                        return c with { IgnoreProjects = next };
                    }, $"Removed '{removed}' from ignore_projects");
                    _selectedIgnoreIndex = Math.Max(0, Math.Min(_selectedIgnoreIndex, ignored.Count - 2));
                    invalidate();
                }),
            ]).ContentHeight(),
            b.HStack(addRow =>
            [
                addRow.TextBox()
                    .State(_newIgnoreState)
                    .OnTextChanged(_ => invalidate())
                    .OnSubmit(_ => AddIgnoreProject(state, invalidate))
                    .FillWidth(),
                addRow.Text(" "),
                addRow.Button("Add Ignore").OnClick(_ => AddIgnoreProject(state, invalidate)),
            ]).ContentHeight(),
        ]).Title($"Ignored Projects ({ignored.Count})").FillHeight();
    }

    private void AddIgnoreProject(ConfigTuiState state, Action invalidate)
    {
        var trimmed = _newIgnoreState.Text.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        var exists = state.DraftConfig.IgnoreProjects.Any(
            existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase));

        if (exists)
        {
            SetTextBoxState(_newIgnoreState, string.Empty);
            state.SetStatus($"'{trimmed}' is already in ignore_projects");
            invalidate();
            return;
        }

        state.UpdateGlobal(c =>
        {
            var next = c.IgnoreProjects.Append(trimmed).ToArray();
            return c with { IgnoreProjects = next };
        }, $"Added '{trimmed}' to ignore_projects");
        SetTextBoxState(_newIgnoreState, string.Empty);
        invalidate();
    }

    private void SyncPathInput(string key, string? configuredValue)
    {
        if (!_pathInputInitialized ||
            !string.Equals(_lastSyncedPathKey, key, StringComparison.Ordinal) ||
            !string.Equals(_lastSyncedConfiguredValue, configuredValue, StringComparison.Ordinal))
        {
            SetTextBoxState(_pathInputState, configuredValue ?? string.Empty);
            _lastSyncedPathKey = key;
            _lastSyncedConfiguredValue = configuredValue;
            _pathInputInitialized = true;
        }
    }

    private void ResetPathField(ConfigTuiState state, PathFieldDiagnostic selected, Action invalidate)
    {
        if (string.Equals(_lastSyncedPathKey, selected.Key, StringComparison.Ordinal))
        {
            SetTextBoxState(_pathInputState, string.Empty);
            _lastSyncedConfiguredValue = null;
        }

        state.UpdateGlobal(
            c => SetPathValue(c, selected.Key, null),
            $"Reset {selected.Key} to auto-detect");
        invalidate();
    }

    private static void SetTextBoxState(TextBoxState state, string value)
    {
        state.Text = value;
        state.ClearSelection();
        state.CursorPosition = value.Length;
    }

    private static string? NormalizeNullablePath(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? GetConfiguredValue(SubcoreConfig config, string key) => key switch
    {
        "game_dir" => config.GameDir,
        "mods_dir" => config.ModsDir,
        "projects_dir" => config.ProjectsDir,
        "docs_site_path" => config.DocsSitePath,
        _ => null,
    };

    private static SubcoreConfig SetPathValue(SubcoreConfig config, string key, string? value) => key switch
    {
        "game_dir" => config with { GameDir = value },
        "mods_dir" => config with { ModsDir = value },
        "projects_dir" => config with { ProjectsDir = value },
        "docs_site_path" => config with { DocsSitePath = value },
        _ => config,
    };
}
