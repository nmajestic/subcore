---
description: "Install Subcore on Linux or Windows, verify your RimWorld 1.7 setup with subcore doctor, and connect your AI coding assistant."
---

# Getting started

Subcore gives you and your AI coding assistant a fast, safe way to build, inspect, launch, and test RimWorld 1.7 mods without touching your real saves or mod list. This page takes you from a fresh install to a verified setup in a few minutes.

## What you need

- **RimWorld 1.7** (the Waylith engine) installed locally. Older versions of the game are not supported.
- **Linux (`x86_64`)** or **Windows (`x64`)**.
- **The .NET 10 SDK (optional).** You only need this if you build C# mods. Subcore's own binaries are completely self-contained, so you can install Subcore, inspect the game, and make XML mods without installing .NET first.

## Install Subcore

### Linux

Run the install script in your terminal:

```bash
curl -fsSL https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.sh | bash
```

This downloads the latest verified release, installs `subcore`, `subcore-mcp`, and the bundled `Subcore.Link` helper mod into `~/.local/share/subcore`, symlinks `subcore` and `subcore-mcp` into `~/.local/bin`, and runs `subcore install` to connect your AI assistants automatically.

Make sure `~/.local/bin` is on your `PATH`. If your terminal says `subcore: command not found`, add this line to your shell profile (such as `~/.bashrc` or `~/.zshrc`) and open a new terminal:

```bash
export PATH="$HOME/.local/bin:$PATH"
```

**Offline or pinned install:** Download `subcore-linux-x64.tar.gz` and its SHA-256 checksum from GitHub Releases, then run the script against the local archive (replace `/path/to/subcore-linux-x64.tar.gz` and `<sha256>` with your file path and checksum):

```bash
bash scripts/install.sh --from-tarball /path/to/subcore-linux-x64.tar.gz --checksum <sha256>
```

Add `--skip-host-install` if you want to install the binaries without registering AI assistants right away.

### Windows (PowerShell)

Run the install script in PowerShell:

```powershell
irm https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.ps1 | iex
```

This downloads the latest verified release, installs `subcore.exe`, `subcore-mcp.exe`, and the bundled `Subcore.Link` into `%LOCALAPPDATA%\subcore\bin`, adds that folder to your user `PATH`, and runs `subcore.exe install`. Open a new terminal window afterward so future sessions pick up the updated `PATH`.

**Offline or pinned install:** Download `subcore-win-x64.zip` and its SHA-256 checksum from GitHub Releases, then run:

```powershell
.\scripts\install.ps1 -FromZip .\subcore-win-x64.zip -Checksum <sha256>
```

Add `-SkipHostInstall` if you would rather connect your AI assistants later.

### Updating later

Whenever a new version of Subcore is out, update in place with:

```bash
subcore update
```

## Run your first check

Before you start modding, run:

```bash
subcore doctor
```

This is the best first command to run after installing. It gives you a plain-English health check of your whole setup—showing what is ready to go, flagging anything missing, and telling you the exact fix when something needs attention.

Specifically, `subcore doctor` checks:

- **Your RimWorld 1.7 folder** (along with your mods, projects, and log paths) so Subcore knows where the game lives.
- **The .NET 10 SDK** (plus `git` and optional shader tools) so you know whether C# mod builds are ready.
- **Graphics and Vulkan readiness** for visible game windows and screenshots.
- **`Subcore.Link`**, the bundled in-game helper mod that powers live inspection and testing.
- **Every detected AI assistant**, including a quick startup check to confirm its Subcore MCP connection works cleanly.

If anything shows a warning or failure, follow the suggested fix right in the output—or check [Troubleshooting](09-troubleshooting.md) and [Configuration and safety](07-configuration-and-safety.md) if your RimWorld install lives in a custom folder.

## Connecting your AI assistant

The installer runs `subcore install` for you automatically, and you can re-run it anytime (for instance, if you install a new editor later). Subcore detects all **9 supported AI hosts**, registers itself cleanly, and saves a timestamped backup before modifying any existing config file.

Here is how each supported host works:

| Host | What gets installed | Where it lives |
| --- | --- | --- |
| **Claude Code** | Full modding mode: MCP server, 24 skills, and 7 specialist subagents | `~/.claude/skills/subcore/` |
| **Claude Desktop (Code tab)** | Recommended — full modding mode using the same native plugin as Claude Code | `~/.claude/skills/subcore/` |
| **Claude Desktop (Chat tab)** | MCP server and prompts for inspecting and launching (pair with a filesystem MCP to edit files) | `~/.config/Claude/claude_desktop_config.json` (Linux) or `%APPDATA%\Claude\claude_desktop_config.json` (Windows) |
| **Antigravity App & CLI (`agy`)** | Full modding mode: shared native plugin with MCP, skills, and subagents | `~/.gemini/config/plugins/subcore/` |
| **T3 Code** | MCP registered once (hot-reloads for new threads), portable skills/rules/subagents synced across `antigravity`, `claudeAgent`, and `codex`, and automatic MCP deconfliction when Claude Code is also installed | `~/.t3/userdata/settings.json` (Linux), `%USERPROFILE%\.t3\userdata\settings.json` (Windows), or `T3CODE_HOME` |
| **Codex CLI** | MCP server registered automatically | `~/.codex/config.toml` |
| **Cursor** | MCP server registered automatically | `~/.cursor/mcp.json` |
| **OpenCode** | MCP server registered automatically | `~/.config/opencode/opencode.json` |
| **VS Code** | MCP server registered automatically | `~/.config/Code/User/mcp.json` (Linux) or `%APPDATA%\Code\User\mcp.json` (Windows) |

Note that Claude Desktop's **Cowork** mode is not supported, because it runs inside a separate VM away from your local RimWorld installation.

**Using another MCP-compatible tool?** Run:

```bash
subcore install --print-mcp-json
```

This prints a ready-to-paste MCP server snippet without touching any files on your machine.

> **Don't forget to reload:** After running `subcore install`, restart your AI app so it loads Subcore's tools. In **T3 Code**, starting a new thread is enough; in **Claude Code**, you can run `/reload-plugins`.

For tips on prompting and getting the most out of each assistant, see [Working with AI assistants](03-working-with-ai-assistants.md).

## Graphics and headless mode

You do not need a special graphics setup to start using Subcore.

- **Headless mode (no window, no GPU needed):** Subcore can launch RimWorld headless—without opening a window or needing Vulkan—for fast startup checks, reading logs, verifying XML defs, and running automated test scenarios.
- **Visible windows and screenshots:** When you want to open a playable test window or capture screenshots of your mod in action, RimWorld 1.7 uses Vulkan. On most desktops with current GPU drivers, this works out of the box. On Linux machines without a hardware Vulkan driver (such as a VM or remote box), installing Mesa's software Vulkan driver (`lavapipe`) lets screenshots and windowed runs work anyway.

## Where to go next

| I want to | Read |
| --- | --- |
| Build and test a working RimWorld 1.7 mod in 10 minutes | [Your first mod](04-your-first-mod.md) |
| Read the full end-to-end handbook | [Complete guide](02-complete-guide.md) |
| Learn how Subcore works with Claude, Antigravity, T3 Code, and other assistants | [Working with AI assistants](03-working-with-ai-assistants.md) |
| Inspect live games, logs, and screenshots while testing | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Run automated scenarios and check compatibility with other mods | [Scenarios and compatibility](06-scenarios-and-compatibility.md) |
| Customize paths, safety guardrails, and settings | [Configuration and safety](07-configuration-and-safety.md) |
| Look up CLI commands and flags quickly | [Command cheat sheet](08-command-cheat-sheet.md) |
| Fix an install, Vulkan, or AI host connection issue | [Troubleshooting](09-troubleshooting.md) |
