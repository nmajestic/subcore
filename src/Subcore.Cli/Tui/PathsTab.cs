using Hex1b;
using Hex1b.Input;
using Hex1b.Widgets;
using Subcore.Core.Configuration;

namespace Subcore.Cli.Tui;

internal sealed class PathsTab : IConfigTuiTab
{
    private int _selectedPathIndex;
    private int _selectedIgnoreIndex;
    private string _newIgnoreProject = string.Empty;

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
            .Select(d =>
            {
                var status = d.IsValid ? $"OK: {d.Badge}" : $"INVALID: {d.Badge}";
                return $"{d.Key,-14} [{status}] {d.SourceLabel}";
            })
            .ToArray();

        return h.VStack(left =>
        [
            left.Border(b =>
            [
                b.List(listItems)
                    .OnSelectionChanged(e =>
                    {
                        _selectedPathIndex = e.SelectedIndex;
                        invalidate();
                    })
                    .OnItemActivated(_ =>
                    {
                        ResetPathField(state, selected, invalidate);
                    })
                    .InputBindings(bindings =>
                    {
                        bindings.Key(Hex1bKey.R).Action(_ => ResetPathField(state, selected, invalidate));
                    })
                    .FillHeight(),
            ]).Title("Paths (4)").FillHeight(),
            left.Border(b => BuildSummaryLines(b, selected)).Title($"Details: {selected.Label}").ContentHeight(),
        ]).FixedWidth(64).FillHeight();
    }

    private static Hex1bWidget[] BuildSummaryLines(
        WidgetContext<VStackWidget> b,
        PathFieldDiagnostic selected)
    {
        var lines = new List<Hex1bWidget>
        {
            b.Text($"Key: {selected.Key} | Source: {selected.SourceLabel}"),
            b.Text($"Validation: [{(selected.IsValid ? "OK" : "INVALID")}: {selected.Badge}]"),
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
        var configuredValue = GetConfiguredValue(state.DraftConfig, selected.Key) ?? string.Empty;

        return h.VStack(right =>
        [
            right.Border(b =>
            [
                b.Text($"Editing {selected.Label} ({selected.Key})"),
                b.Text($"Source: {selected.SourceLabel} | Status: [{(selected.IsValid ? "OK" : "INVALID")}: {selected.Badge}]"),
                b.Text($"Preview: {selected.ResolvedPath ?? "(not set)"}"),
                b.Text("Configured value (leave blank for auto-detect):"),
                b.HStack(row =>
                [
                    row.TextBox(configuredValue)
                        .OnTextChanged(e =>
                        {
                            var next = string.IsNullOrWhiteSpace(e.NewText) ? null : e.NewText;
                            state.UpdateGlobal(c => SetPathValue(c, selected.Key, next));
                            invalidate();
                        })
                        .FillWidth(),
                    row.Text(" "),
                    row.Button("Reset").OnClick(_ => ResetPathField(state, selected, invalidate)),
                ]).ContentHeight(),
            ]).Title("Path Editor").ContentHeight(),
            BuildIgnoreProjectsSection(right, ignored, state, invalidate),
        ]).FillWidth().FillHeight();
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
                addRow.TextBox(_newIgnoreProject)
                    .OnTextChanged(e =>
                    {
                        _newIgnoreProject = e.NewText;
                        invalidate();
                    })
                    .OnSubmit(_ => AddIgnoreProject(state, invalidate))
                    .FillWidth(),
                addRow.Text(" "),
                addRow.Button("Add Ignore").OnClick(_ => AddIgnoreProject(state, invalidate)),
            ]).ContentHeight(),
        ]).Title($"Ignored Projects ({ignored.Count})").FillHeight();
    }

    private void AddIgnoreProject(ConfigTuiState state, Action invalidate)
    {
        var trimmed = _newIgnoreProject.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        var exists = state.DraftConfig.IgnoreProjects.Any(
            existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase));

        if (exists)
        {
            _newIgnoreProject = string.Empty;
            state.SetStatus($"'{trimmed}' is already in ignore_projects");
            invalidate();
            return;
        }

        state.UpdateGlobal(c =>
        {
            var next = c.IgnoreProjects.Append(trimmed).ToArray();
            return c with { IgnoreProjects = next };
        }, $"Added '{trimmed}' to ignore_projects");
        _newIgnoreProject = string.Empty;
        invalidate();
    }

    private static void ResetPathField(ConfigTuiState state, PathFieldDiagnostic selected, Action invalidate)
    {
        state.UpdateGlobal(
            c => SetPathValue(c, selected.Key, null),
            $"Reset {selected.Key} to auto-detect");
        invalidate();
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
