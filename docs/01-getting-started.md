---
title: "Getting started"
description: "Install Subcore on Linux or Windows, verify your RimWorld 1.7 setup with subcore doctor, and connect your AI coding assistant."
sidebar:
  order: 1
  label: Getting started
---

<p align="left">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/subcore-logo-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="assets/subcore-logo-light.svg" />
    <img alt="Subcore" src="assets/subcore-logo-light.svg" height="48" />
  </picture>
</p>

This guide takes you from a fresh download to a verified Subcore setup on Linux or Windows. By the end, you will have `subcore` installed, your RimWorld 1.7 environment checked with `subcore doctor`, and your AI coding assistant ready to inspect and test mods.

## What you need

- **RimWorld 1.7** (the Waylith engine) installed locally. Older versions of RimWorld are not supported.
- **Linux (`x86_64`)** or **Windows (`x64`)**.
- **The .NET 10 SDK (optional).** You only need this when building C# mods. Subcore's own binaries are self-contained, so you can install Subcore, inspect vanilla code and defs, and build XML mods without installing .NET first.

## Install Subcore

### Linux

Run the install script in your terminal:

```bash
curl -fsSL https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.sh | bash
```

The script downloads the latest verified release, installs `subcore`, `subcore-mcp`, and the bundled `Subcore.Link` helper mod into `~/.local/share/subcore`, symlinks `subcore` and `subcore-mcp` into `~/.local/bin`, and runs `subcore install` to connect any AI assistants it detects.

Make sure `~/.local/bin` is on your `PATH`. If a new terminal says `subcore: command not found`, add this line to your shell profile (such as `~/.bashrc` or `~/.zshrc`) and open a fresh terminal:

```bash
export PATH="$HOME/.local/bin:$PATH"
```

**Offline or pinned install:** Download `subcore-linux-x64.tar.gz` and its SHA-256 checksum from GitHub Releases, then run the script against the local archive (replacing the path and `<sha256>` with yours):

```bash
bash scripts/install.sh --from-tarball /path/to/subcore-linux-x64.tar.gz --checksum <sha256>
```

Pass `--skip-host-install` if you want to install the binaries first and register AI hosts later.

### Windows (PowerShell)

Run the install script in PowerShell:

```powershell
irm https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.ps1 | iex
```

The script downloads the latest verified release, installs `subcore.exe`, `subcore-mcp.exe`, and `Subcore.Link` into `%LOCALAPPDATA%\subcore\bin`, adds that folder to your User `PATH`, and runs `subcore.exe install`. Open a new terminal window afterward so future sessions pick up the updated `PATH`.

**Offline or pinned install:** Download `subcore-win-x64.zip` and its SHA-256 checksum from GitHub Releases, then run:

```powershell
.\scripts\install.ps1 -FromZip .\subcore-win-x64.zip -Checksum <sha256>
```

Pass `-SkipHostInstall` if you prefer to connect your AI assistants later.

### Updating later

Whenever a new Subcore release ships, update in place with:

```bash
subcore update
```

Use `subcore update --check` first if you only want to see whether a newer version is available.

## Verify your setup with `subcore doctor`

Before creating or testing a mod, run:

```bash
subcore doctor
```

`subcore doctor` checks your whole environment in one pass and prints plain-English fixes next to anything that needs attention. Specifically, it verifies:

- **Your RimWorld 1.7 paths:** your game install, mods directory, projects folder, and log paths.
- **Build tools:** the .NET 10 SDK (for C# mods), `git`, and optional shader tools.
- **Vulkan readiness:** whether RimWorld 1.7 can initialize graphics for test launches and captures.
- **`Subcore.Link`:** the bundled in-game bridge mod that powers live inspection, hot reload, and scenarios.
- **Detected AI hosts:** every supported assistant on your machine, including a quick startup check to confirm its Subcore MCP connection responds cleanly, plus provider, fallback, and sync-drift checks whenever role-based model routing is enabled.

If `subcore doctor` flags a missing RimWorld folder or host issue, follow the suggested fix right in the output. You can also run `subcore config` in a terminal to open the interactive configuration screen for editing paths, test profiles, AI hosts, and optional role-based model routing (`subcore config show` and `--json` always print plain output), or check [Configuration and safety](07-configuration-and-safety.md) and [Troubleshooting](09-troubleshooting.md) for common fixes.

## Connect your AI assistant

The installer runs `subcore install` automatically, and you can re-run it any time you install a new editor or assistant. Subcore detects all **9 supported AI hosts**, wires them up, and saves a timestamped backup before editing any existing config file.

| Host | What gets installed | Where it lives |
| --- | --- | --- |
| **Claude Code** | Full modding mode: MCP server, 25 skills, and 11 specialist subagents | `~/.claude/skills/subcore/` |
| **Claude Desktop (Code tab)** | Recommended: full modding mode using the same native plugin as Claude Code | `~/.claude/skills/subcore/` |
| **Claude Desktop (Chat tab)** | MCP server and prompts for inspecting and launching (pair with a filesystem MCP to edit files) | `~/.config/Claude/claude_desktop_config.json` (Linux) or `%APPDATA%\Claude\claude_desktop_config.json` (Windows) |
| **Antigravity App & CLI (`agy`)** | Full modding mode: shared native plugin with MCP, skills, and subagents | `~/.gemini/config/plugins/subcore/` |
| **T3 Code** | MCP registered once (hot-reloads for new threads), portable skills/rules/subagents synced across `antigravity`, `claudeAgent`, and `codex`, plus automatic MCP deconfliction when Claude Code is also installed | `~/.t3/userdata/settings.json` (Linux), `%USERPROFILE%\.t3\userdata\settings.json` (Windows), or `T3CODE_HOME` |
| **Codex CLI** | MCP server registered automatically | `~/.codex/config.toml` |
| **Cursor** | MCP server registered automatically | `~/.cursor/mcp.json` |
| **OpenCode** | MCP server registered automatically | `~/.config/opencode/opencode.json` |
| **VS Code** | MCP server registered automatically | `~/.config/Code/User/mcp.json` (Linux) or `%APPDATA%\Code\User\mcp.json` (Windows) |

> **Note:** Claude Desktop's **Cowork** mode is not supported because it runs inside a separate VM without access to your local RimWorld installation.

**Using another MCP-compatible client?** Print a ready-to-paste MCP server snippet without touching any files on disk:

```bash
subcore install --print-mcp-json
```

> **Tip:** After running `subcore install`, restart your AI app so it loads Subcore's tools. In **T3 Code**, starting a new thread is enough; in **Claude Code**, you can run `/reload-plugins`.

For prompts, skills, specialist helpers, and repo-level `AGENTS.md` setup, read [Working with AI assistants](03-working-with-ai-assistants.md).

## Graphics, headless runs, and Vulkan

You do not need a GPU for offline modding tasks, and you do not have to let RimWorld steal focus during test runs:

- **Offline tools need no GPU:** Indexing (`subcore index`), searching vanilla C# and XML (`subcore src`, `subcore def`), linting, building, and dry-running patches all run purely offline with no graphics driver required.
- **Hidden test launches (`--window hidden`):** By default, Subcore launches RimWorld with `-NoWindow` so test games stay out of your way while running startup checks, logs, scenarios, and `subcore capture def`. Because RimWorld 1.7's Waylith engine initializes Vulkan on startup, launching the game still needs a working Vulkan driver.
- **Desktops, VMs, and virtual displays:** On most Linux and Windows desktops with up-to-date GPU drivers, Vulkan works out of the box for hidden, virtual, and visible runs. On Linux VMs or headless boxes without a hardware Vulkan GPU, installing Mesa's software Vulkan driver (`lavapipe` / `vulkan-swrast`) lets test launches and captures run cleanly. See [Troubleshooting](09-troubleshooting.md#screenshots-or-visible-launches-fail-on-linux-vulkan-and-headless) for package commands.

## Where to go next

| I want to | Read |
| --- | --- |
| Build and hot-reload a working RimWorld 1.7 mod in 10 minutes | [Build your first mod](04-your-first-mod.md) |
| Read the full end-to-end modding handbook | [The complete guide](02-complete-guide.md) |
| Get great results with Claude, Antigravity, T3 Code, Cursor, or another host | [Working with AI assistants](03-working-with-ai-assistants.md) |
| Hot-reload edits, inspect live colonies, and debug `.rws` saves | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Run automated scenarios and check cross-mod compatibility | [Scenarios and compatibility](06-scenarios-and-compatibility.md) |
| Customize paths, test profiles, and safety guardrails | [Configuration and safety](07-configuration-and-safety.md) |
| Look up CLI commands, flags, and MCP tools quickly | [Command cheat sheet](08-command-cheat-sheet.md) |
| Fix an install, Vulkan, or AI host connection issue | [Troubleshooting](09-troubleshooting.md) |
