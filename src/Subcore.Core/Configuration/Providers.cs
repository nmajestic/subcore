namespace Subcore.Core.Configuration;

public static class Providers
{
    public static string CanonicalProviderKey(string providerOrDriver)
    {
        if (string.IsNullOrWhiteSpace(providerOrDriver))
            return string.Empty;

        var normalized = providerOrDriver.Trim().ToLowerInvariant();
        return normalized switch
        {
            "claude" or "claudeagent" or "claude-agent" or "claude-code" or "claude_code" or "claude-desktop" or "claude_desktop" or "anthropic" => "claude",
            "antigravity" or "antigravity-app" or "antigravity_app" or "antigravity-cli" or "antigravity_cli" or "agy" or "gemini" or "google" => "antigravity",
            "codex" or "codex-cli" or "codex_cli" or "openai" => "codex",
            "cursor" => "cursor",
            "opencode" or "open-code" or "open_code" => "opencode",
            "vscode" or "vs-code" or "vs_code" or "copilot" => "vscode",
            "t3-code" or "t3_code" or "t3code" => "t3-code",
            "inherit" => "inherit",
            _ => normalized,
        };
    }

    public static string ProviderLabel(string? provider) =>
        CanonicalProviderKey(provider ?? string.Empty) switch
        {
            "claude" => "Claude",
            "codex" => "Codex",
            "antigravity" => "Antigravity",
            "opencode" => "OpenCode",
            "cursor" => "Cursor",
            "vscode" => "VS Code",
            "t3-code" => "T3 Code",
            "" => "Any",
            var other => other,
        };
}
