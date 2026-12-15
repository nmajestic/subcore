using Hex1b;
using Hex1b.Widgets;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Tui;

internal sealed class AiHostsTab : IConfigTuiTab
{
    private sealed record HostSpec(
        HostKind Kind,
        string Id,
        string DisplayName,
        bool SupportsPluginDir,
        bool SupportsConfigFile,
        Func<HostOverridesConfig, HostOverride?> GetOverride,
        Func<HostOverridesConfig, HostOverride?, HostOverridesConfig> SetOverride);

    private static readonly IReadOnlyList<HostSpec> CanonicalHosts =
    [
        new(HostKind.ClaudeCode, "claude-code", "Claude Code", SupportsPluginDir: true, SupportsConfigFile: false,
            h => h.ClaudeCode, (h, v) => h with { ClaudeCode = v }),
        new(HostKind.ClaudeDesktop, "claude-desktop", "Claude Desktop", SupportsPluginDir: true, SupportsConfigFile: true,
            h => h.ClaudeDesktop, (h, v) => h with { ClaudeDesktop = v }),
        new(HostKind.AntigravityApp, "antigravity-app", "Antigravity App", SupportsPluginDir: true, SupportsConfigFile: false,
            h => h.AntigravityApp, (h, v) => h with { AntigravityApp = v }),
        new(HostKind.AntigravityCli, "antigravity-cli", "Antigravity CLI", SupportsPluginDir: true, SupportsConfigFile: false,
            h => h.AntigravityCli, (h, v) => h with { AntigravityCli = v }),
        new(HostKind.CodexCli, "codex-cli", "Codex CLI", SupportsPluginDir: false, SupportsConfigFile: true,
            h => h.CodexCli, (h, v) => h with { CodexCli = v }),
        new(HostKind.Cursor, "cursor", "Cursor", SupportsPluginDir: false, SupportsConfigFile: true,
            h => h.Cursor, (h, v) => h with { Cursor = v }),
        new(HostKind.OpenCode, "opencode", "OpenCode", SupportsPluginDir: false, SupportsConfigFile: true,
            h => h.OpenCode, (h, v) => h with { OpenCode = v }),
        new(HostKind.VsCode, "vscode", "VS Code", SupportsPluginDir: false, SupportsConfigFile: true,
            h => h.VsCode, (h, v) => h with { VsCode = v }),
        new(HostKind.T3Code, "t3-code", "T3 Code", SupportsPluginDir: true, SupportsConfigFile: true,
            h => h.T3Code, (h, v) => h with { T3Code = v }),
    ];

    private readonly TextBoxState _mcpCommandState = new();
    private readonly TextBoxState _binaryState = new();
    private readonly TextBoxState _pluginDirState = new();
    private readonly TextBoxState _configFileState = new();

    private bool _initialized;
    private int _selectedHostIndex;
    private string? _lastSeenMcpCommand;
    private HostKind? _lastSeenHostKind;
    private HostOverride? _lastSeenHostOverride;

    public string Id => "hosts";

    public string Title => "AI Hosts";

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(invalidate);

        SyncInputsFromDraftIfNeeded(state);

        var inspected = InspectHostsSafely(state);
        var byId = inspected.ToDictionary(h => h.Id, StringComparer.OrdinalIgnoreCase);

        var selectedSpec = CanonicalHosts[Math.Clamp(_selectedHostIndex, 0, CanonicalHosts.Count - 1)];
        byId.TryGetValue(selectedSpec.Id, out var selectedDoctor);
        var selectedOverride = state.DraftConfig.Hosts is { } hosts ? selectedSpec.GetOverride(hosts) : null;

        var rowLabels = CanonicalHosts
            .Select(spec =>
            {
                byId.TryGetValue(spec.Id, out var item);
                var hasOverride = state.DraftConfig.Hosts is { } h && HasAnyField(spec.GetOverride(h));
                var badge = FormatBadge(item);
                return hasOverride
                    ? $"{spec.DisplayName} {badge} [*]"
                    : $"{spec.DisplayName} {badge}";
            })
            .ToArray();

        var saveAndSyncLabel = state.ModelsOrHostsChanged
            ? "Save & Sync Hosts (S) [changes pending]"
            : "Save & Sync Hosts (S)";

        return ctx.VStack(v =>
        [
            v.Border(top =>
            [
                top.HStack(row =>
                [
                    row.Text("mcp_command: "),
                    row.TextBox()
                        .State(_mcpCommandState)
                        .OnTextChanged(e =>
                        {
                            var normalized = NormalizeNullable(e.NewText);
                            _lastSeenMcpCommand = normalized;
                            state.UpdateGlobal(c => c with { McpCommand = normalized });
                            invalidate();
                        })
                        .FillWidth(),
                    row.Text(" "),
                    row.Button("Reset mcp_command").OnClick(_ =>
                    {
                        SetTextBoxState(_mcpCommandState, string.Empty);
                        _lastSeenMcpCommand = null;
                        state.UpdateGlobal(c => c with { McpCommand = null }, "Reset mcp_command to auto-detect");
                        invalidate();
                    }),
                ]),
                top.Text(ResolveMcpHint(state)).Ellipsis(),
                top.HStack(actions =>
                [
                    actions.Button(saveAndSyncLabel).OnClick(_ =>
                    {
                        state.TrySaveAndSync(out var _);
                        invalidate();
                    }),
                    actions.Text(" "),
                    actions.Button("Save Only (s)").OnClick(_ =>
                    {
                        state.TrySave(out var _);
                        invalidate();
                    }),
                ]),
            ]).Title("MCP Command & Host Sync").ContentHeight(),

            v.HStack(split =>
            [
                split.Border(left =>
                [
                    left.List(rowLabels)
                        .FocusedIndex(_selectedHostIndex)
                        .OnFocusChanged(e => SelectHost(state, e.FocusedIndex, invalidate))
                        .OnSelectionChanged(e => SelectHost(state, e.SelectedIndex, invalidate))
                        .FillHeight(),
                ]).Title("AI Hosts (9)").FixedWidth(44).FillHeight(),

                split.Border(right =>
                    [
                        right.VScrollPanel(body => BuildDetailPane(body, state, invalidate, selectedSpec, selectedDoctor, selectedOverride))
                            .FillHeight(),
                    ])
                    .Title($"Host Details: {selectedSpec.DisplayName}")
                    .FillWidth()
                    .FillHeight(),
            ]).FillHeight(),
        ]).FillHeight();
    }

    private Hex1bWidget[] BuildDetailPane(
        WidgetContext<VStackWidget> right,
        ConfigTuiState state,
        Action invalidate,
        HostSpec spec,
        HostDoctorItem? doctor,
        HostOverride? currentOverride)
    {
        var badge = FormatBadge(doctor);
        var method = doctor?.InstallMethod.ToString() ?? InstallMethod.Unknown.ToString();
        var targetPath = doctor?.Path ?? "(none)";
        var detail = doctor?.Detail ?? "not found";
        var showPluginDir = spec.SupportsPluginDir || !string.IsNullOrWhiteSpace(_pluginDirState.Text) || !string.IsNullOrWhiteSpace(currentOverride?.PluginDir);
        var showConfigFile = spec.SupportsConfigFile || !string.IsNullOrWhiteSpace(_configFileState.Text) || !string.IsNullOrWhiteSpace(currentOverride?.ConfigFile);

        var widgets = new List<Hex1bWidget>
        {
            right.Text($"Status: {badge} | Method: {method}"),
            right.Text($"Target: {targetPath}").Ellipsis(),
            right.Text($"Detail: {detail}").Wrap(),
        };

        if (!string.IsNullOrWhiteSpace(doctor?.Fix))
            widgets.Add(right.Text($"Fix: {doctor.Fix}").Wrap());

        widgets.Add(right.Text(string.Empty));
        widgets.Add(right.Text("Host Overrides (leave blank for default):"));
        widgets.Add(right.HStack(row =>
        [
            row.Text("binary:      "),
            row.TextBox()
                .State(_binaryState)
                .OnTextChanged(e =>
                {
                    CommitHostOverrideInputs(
                        state,
                        spec,
                        e.NewText,
                        showPluginDir ? _pluginDirState.Text : null,
                        showConfigFile ? _configFileState.Text : null);
                    invalidate();
                })
                .FillWidth(),
        ]));

        if (showPluginDir)
        {
            widgets.Add(right.HStack(row =>
            [
                row.Text("plugin_dir:  "),
                row.TextBox()
                    .State(_pluginDirState)
                    .OnTextChanged(e =>
                    {
                        CommitHostOverrideInputs(
                            state,
                            spec,
                            _binaryState.Text,
                            e.NewText,
                            showConfigFile ? _configFileState.Text : null);
                        invalidate();
                    })
                    .FillWidth(),
            ]));
        }

        if (showConfigFile)
        {
            widgets.Add(right.HStack(row =>
            [
                row.Text("config_file: "),
                row.TextBox()
                    .State(_configFileState)
                    .OnTextChanged(e =>
                    {
                        CommitHostOverrideInputs(
                            state,
                            spec,
                            _binaryState.Text,
                            showPluginDir ? _pluginDirState.Text : null,
                            e.NewText);
                        invalidate();
                    })
                    .FillWidth(),
            ]));
        }

        widgets.Add(right.Text(string.Empty));
        widgets.Add(right.HStack(actions =>
        [
            actions.Button("Apply Override").OnClick(_ =>
            {
                CommitHostOverrideInputs(
                    state,
                    spec,
                    _binaryState.Text,
                    showPluginDir ? _pluginDirState.Text : null,
                    showConfigFile ? _configFileState.Text : null,
                    $"Updated {spec.DisplayName} override");
                invalidate();
            }),
            actions.Text(" "),
            actions.Button("Reset Host to Default").OnClick(_ =>
            {
                SetTextBoxState(_binaryState, string.Empty);
                SetTextBoxState(_pluginDirState, string.Empty);
                SetTextBoxState(_configFileState, string.Empty);
                ApplyHostOverride(state, spec, overrideValue: null, $"Reset {spec.DisplayName} to default");
                invalidate();
            }),
        ]));

        return [.. widgets];
    }

    private void SyncInputsFromDraftIfNeeded(ConfigTuiState state)
    {
        var selectedSpec = CanonicalHosts[Math.Clamp(_selectedHostIndex, 0, CanonicalHosts.Count - 1)];
        var currentOverride = state.DraftConfig.Hosts is { } hosts ? selectedSpec.GetOverride(hosts) : null;

        if (!_initialized)
        {
            _initialized = true;
            SetTextBoxState(_mcpCommandState, state.DraftConfig.McpCommand ?? string.Empty);
            _lastSeenMcpCommand = state.DraftConfig.McpCommand;
            LoadHostOverrideInputs(state, selectedSpec);
            return;
        }

        if (!string.Equals(_lastSeenMcpCommand, state.DraftConfig.McpCommand, StringComparison.Ordinal))
        {
            SetTextBoxState(_mcpCommandState, state.DraftConfig.McpCommand ?? string.Empty);
            _lastSeenMcpCommand = state.DraftConfig.McpCommand;
        }

        if (_lastSeenHostKind != selectedSpec.Kind || !Equals(_lastSeenHostOverride, currentOverride))
            LoadHostOverrideInputs(state, selectedSpec);
    }

    private void SelectHost(ConfigTuiState state, int index, Action invalidate)
    {
        if (index >= 0 && index < CanonicalHosts.Count && index != _selectedHostIndex)
        {
            _selectedHostIndex = index;
            LoadHostOverrideInputs(state, CanonicalHosts[_selectedHostIndex]);
            invalidate();
        }
    }

    private void LoadHostOverrideInputs(ConfigTuiState state, HostSpec spec)
    {
        var ovr = state.DraftConfig.Hosts is { } hosts ? spec.GetOverride(hosts) : null;
        SetTextBoxState(_binaryState, ovr?.Binary ?? string.Empty);
        SetTextBoxState(_pluginDirState, ovr?.PluginDir ?? string.Empty);
        SetTextBoxState(_configFileState, ovr?.ConfigFile ?? string.Empty);
        _lastSeenHostKind = spec.Kind;
        _lastSeenHostOverride = ovr;
    }

    private static void SetTextBoxState(TextBoxState state, string value)
    {
        state.Text = value;
        state.ClearSelection();
        state.CursorPosition = value.Length;
    }

    private void CommitHostOverrideInputs(
        ConfigTuiState state,
        HostSpec spec,
        string? binary,
        string? pluginDir,
        string? configFile,
        string? status = null)
    {
        var updated = BuildNormalizedOverride(binary, pluginDir, configFile);
        ApplyHostOverride(state, spec, updated, status);
    }

    private void ApplyHostOverride(ConfigTuiState state, HostSpec spec, HostOverride? overrideValue, string? status)
    {
        var baseHosts = state.DraftConfig.Hosts ?? new HostOverridesConfig();
        var nextHosts = spec.SetOverride(baseHosts, overrideValue);
        var cleanedHosts = IsAllOverridesEmpty(nextHosts) ? null : nextHosts;

        _lastSeenHostKind = spec.Kind;
        _lastSeenHostOverride = overrideValue;
        state.UpdateGlobal(c => c with { Hosts = cleanedHosts }, status);
    }

    private static HostOverride? BuildNormalizedOverride(string? binary, string? pluginDir, string? configFile)
    {
        var b = NormalizeNullable(binary);
        var p = NormalizeNullable(pluginDir);
        var c = NormalizeNullable(configFile);
        return b is null && p is null && c is null
            ? null
            : new HostOverride { Binary = b, PluginDir = p, ConfigFile = c };
    }

    private static bool HasAnyField(HostOverride? ovr) =>
        ovr is not null &&
        (!string.IsNullOrWhiteSpace(ovr.Binary) ||
         !string.IsNullOrWhiteSpace(ovr.PluginDir) ||
         !string.IsNullOrWhiteSpace(ovr.ConfigFile));

    private static bool IsAllOverridesEmpty(HostOverridesConfig hosts) =>
        !HasAnyField(hosts.ClaudeCode) &&
        !HasAnyField(hosts.ClaudeDesktop) &&
        !HasAnyField(hosts.AntigravityApp) &&
        !HasAnyField(hosts.AntigravityCli) &&
        !HasAnyField(hosts.CodexCli) &&
        !HasAnyField(hosts.Cursor) &&
        !HasAnyField(hosts.OpenCode) &&
        !HasAnyField(hosts.VsCode) &&
        !HasAnyField(hosts.T3Code);

    private static string? NormalizeNullable(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FormatBadge(HostDoctorItem? item)
    {
        if (item is null || !item.Found)
            return "[not found]";
        if (!item.Registered)
            return "[not registered]";
        if (!item.UpToDate)
            return "[drift]";
        if (item.Status != CheckStatus.Ok)
            return "[warn]";
        return "[synced]";
    }

    private static IReadOnlyList<HostDoctorItem> InspectHostsSafely(ConfigTuiState state)
    {
        try
        {
            return ModelRoutingDiagnostics.InspectHostsWithoutMcpProbe(state.Host, state.DraftConfig, state.System);
        }
        catch (Exception ex) when (ex is SubcoreException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return [];
        }
    }

    private static string ResolveMcpHint(ConfigTuiState state)
    {
        if (!string.IsNullOrWhiteSpace(state.DraftConfig.McpCommand))
            return $"Override: {state.DraftConfig.McpCommand}";

        try
        {
            var resolved = McpServerLocator.Resolve(state.Host, state.DraftConfig, system: state.System);
            var args = resolved.Args.Count > 0 ? $" {string.Join(" ", resolved.Args)}" : string.Empty;
            return $"Auto-detected: {resolved.Command}{args}";
        }
        catch (SubcoreException)
        {
            return "(auto-detect subcore-mcp)";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"Invalid mcp_command path: {ex.Message}";
        }
    }
}
