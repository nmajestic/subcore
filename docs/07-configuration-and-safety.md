---
title: "Configuration and safety"
description: "Configure Subcore's global and per-mod settings, environment variables, and understand the safety boundaries that protect your saves, mods, and Workshop."
sidebar:
  order: 7
  label: Configuration and safety
---

This guide explains how to customize Subcore's paths, test profiles, and AI host overrides using plain JSON files or environment variables, and walks through the safety boundaries that keep your personal saves, installed mods, git repos, and Steam Workshop releases protected.

## Global configuration (`config.json`)

Subcore reads its optional global configuration from:

- **Linux:** `~/.config/subcore/config.json` (or `$XDG_CONFIG_HOME/subcore/config.json` when `XDG_CONFIG_HOME` is set)
- **Windows:** `%APPDATA%\subcore\config.json` (typically `C:\Users\<you>\AppData\Roaming\subcore\config.json`)

Every field is optional. If `config.json` does not exist, Subcore behaves the same as with an empty file. All keys use `snake_case`, JSON comments and trailing commas are accepted, and unknown keys raise an error so typos fail loudly instead of being silently ignored.

### Global settings reference

| Key | Type | What it controls |
| --- | --- | --- |
| `game_dir` | string | Path to your RimWorld 1.7 installation folder. |
| `mods_dir` | string | Folder where `subcore deploy` installs built mods. Defaults to `<game_dir>/Mods`. |
| `projects_dir` | string | Root folder holding your mod repositories. Defaults to `~/Projects`. |
| `docs_site_path` | string | Path to a local documentation site repository or folder for mod docs syncing. |
| `ignore_projects` | string[] | Folder names (or paths relative to `projects_dir`) excluded from `subcore deploy --all` and linked worktree access. |
| `profiles` | object | Named test setups, each containing a `mods` array of RimWorld package IDs to load alongside the mod under test. |
| `mcp_command` | string | Explicit executable path for `subcore-mcp`, overriding automatic discovery during `subcore install` and `subcore doctor`. |
| `hosts` | object | Per-host overrides (`binary`, `plugin_dir`, `config_file`) for supported AI clients. |

#### About `profiles`

Each entry under `profiles` defines an isolated test environment with extra mods loaded alongside the mod you are testing (see [Scenarios and compatibility](06-scenarios-and-compatibility.md) for running compatibility matrices across profiles):

- Profile names must start with a lowercase letter or digit and contain only lowercase letters, digits, `-`, and `_`.
- Only `default` works for launches and scenarios without being declared in `config.json`. Passing an undefined profile name raises an error so a typo never silently runs a test without the mods you intended. (`subcore compat` also includes three built-in matrix presets automatically: `core-only`, `all-dlc`, and `harmony`.)

#### About `hosts`

If an AI client lives in a non-standard path, override it under `hosts` using any of these keys:

`claude_code`, `claude_desktop`, `antigravity_app`, `antigravity_cli`, `codex_cli`, `cursor`, `open_code`, `vs_code`, `t3_code`

Each host entry accepts up to three optional fields: `binary`, `plugin_dir`, and `config_file`.

### Example `config.json`

```json
{
  "game_dir": "/home/alex/.local/share/Steam/steamapps/common/RimWorld",
  "mods_dir": "/home/alex/.local/share/Steam/steamapps/common/RimWorld/Mods",
  "projects_dir": "~/Projects",
  "docs_site_path": "~/Projects/docs",
  "ignore_projects": [
    "archive",
    "scratch-experiments"
  ],
  "profiles": {
    "harmony": {
      "mods": [
        "brrainz.harmony"
      ]
    },
    "compat": {
      "mods": [
        "brrainz.harmony",
        "oskarpotocki.vanillafactionsexpanded.core"
      ]
    }
  },
  "mcp_command": "/home/alex/.local/bin/subcore-mcp",
  "hosts": {
    "claude_code": {
      "binary": "/usr/local/bin/claude",
      "plugin_dir": "/home/alex/.claude/plugins/subcore"
    },
    "t3_code": {
      "config_file": "/home/alex/.t3/userdata/settings.json"
    }
  }
}
```

### How path precedence works

For `game_dir`, `mods_dir`, and `projects_dir`, Subcore checks four sources in order and stops at the first one that is set:

1. **CLI flags:** `--game-dir`, `--mods-dir`, `--projects-dir`
2. **Environment variables:** `SUBCORE_GAME_DIR`, `SUBCORE_MODS_DIR`, `SUBCORE_PROJECTS_DIR`
3. **Global config file:** `game_dir`, `mods_dir`, `projects_dir` in `config.json`
4. **Auto-detection:** Steam library detection for RimWorld, `<game_dir>/Mods` for mods, and `~/Projects` for projects

> **Note:** If a higher-priority source points to a folder that does not exist (or is not a valid RimWorld install), Subcore stops with an error rather than quietly falling through to a different folder you did not ask for.

### Checking and editing configuration

- **From your terminal:** Run `subcore config` to see the exact resolved path for each folder and which source provided it (add `--json` for structured output).
- **From an AI assistant:** Call the `subcore_config` MCP tool with `action="get"` to inspect resolved paths and profiles, or `action="set"` to update `game_dir`, `mods_dir`, `projects_dir`, or add and remove entries in `profiles`. Passing an empty string (`""`) for a path clears its saved override so auto-detection takes over again.

See the [Command cheat sheet](08-command-cheat-sheet.md) for the full list of CLI flags and MCP tools.

## Per-mod configuration (`subcore.json`) and opt-in `t3.json`

### Optional `subcore.json`

Drop an optional `subcore.json` file at the root of a mod repository to customize how Subcore builds, deploys, documents, or tests that specific mod. Like `config.json`, every key is optional, uses `snake_case`, and unknown keys are rejected.

| Key | Type | What it controls |
| --- | --- | --- |
| `folder` | string | Deployed folder name inside `Mods/`. Defaults to the mod's `packageId`. |
| `solution` | string | Specific `.sln` or `.csproj` path to build when the repository contains more than one. |
| `extra_files` | string[] | Additional files or folders to include in deployed builds alongside standard RimWorld mod folders. |
| `docs_slug` | string | URL slug for this mod's documentation section when syncing to a docs site. |
| `test_profile` | string | Default named test profile from `config.json` to use when launching or testing this mod. |

Example `subcore.json`:

```json
{
  "folder": "MyCoolMod",
  "solution": "Source/MyCoolMod.sln",
  "extra_files": [
    "LICENSE",
    "CHANGELOG.md"
  ],
  "docs_slug": "my-cool-mod",
  "test_profile": "harmony"
}
```

### Opt-in `t3.json` for T3 Code

If you use T3 Code, pass `--t3` to `subcore new`, `subcore adopt`, `subcore agents init`, or `subcore agents sync` to create or update a `t3.json` preset in the mod repository root.

The preset configures T3 Code to open threads in isolated git worktrees (`"defaultThreadEnvMode": "worktree"`) and registers four convenience scripts:

- **Build & Check:** `subcore check`
- **Deploy & Launch:** `subcore deploy --launch`
- **Run Scenarios:** `subcore scenario run`
- **Hot Reload:** `subcore deploy --watch --hot-reload`

When `t3.json` already exists, Subcore merges non-destructively: your existing top-level properties and custom scripts stay intact, and only missing preset scripts are added. See [Working with AI assistants](03-working-with-ai-assistants.md) for host setup details.

## Useful environment variables

| Variable | Platform | Purpose |
| --- | --- | --- |
| `SUBCORE_GAME_DIR` | Linux, Windows | Overrides the RimWorld install path (takes precedence over `config.json`). |
| `SUBCORE_MODS_DIR` | Linux, Windows | Overrides the mod deploy destination folder. |
| `SUBCORE_PROJECTS_DIR` | Linux, Windows | Overrides the root folder containing your mod repositories. |
| `SUBCORE_INSTALL_DIR` | Linux, Windows | Custom directory where the install scripts and `subcore update` place Subcore binaries. |
| `T3CODE_HOME` | Linux, Windows | Overrides the T3 Code data directory used when installing or syncing Subcore's T3 Code integration. |
| `XDG_CONFIG_HOME` | Linux | Base config directory (`$XDG_CONFIG_HOME/subcore/config.json`). Defaults to `~/.config`. |
| `XDG_CACHE_HOME` | Linux | Base cache directory for local indexes and isolated test profiles (`$XDG_CACHE_HOME/subcore`). Defaults to `~/.cache`. |
| `XDG_RUNTIME_DIR` | Linux | Base runtime directory for active session state and Subcore Link sockets (`$XDG_RUNTIME_DIR/subcore`). Falls back to a per-user folder under `/tmp`. |

On Windows, Subcore stores caches under `%LOCALAPPDATA%\subcore\cache` and runtime files under `%LOCALAPPDATA%\subcore\run`.

## How Subcore keeps your machine, saves, and Workshop safe

Subcore is built so you can iterate quickly, even with autonomous AI assistants, without putting your personal saves, other mods, git history, or Steam Workshop listings at risk.

### Your real RimWorld saves and mod list stay untouched

Every `subcore launch` runs RimWorld inside an isolated profile directory under Subcore's cache folder (`~/.cache/subcore/profiles/<name>` on Linux, `%LOCALAPPDATA%\subcore\cache\profiles\<name>` on Windows). Each profile gets its own `ModsConfig.xml`, `Prefs.xml`, saves, and `Player.log`. Your personal colonies, preferences, and everyday mod list are never modified. See [Live testing and debugging](05-live-testing-and-debugging.md) for day-to-day launch workflows.

### Your other installed mods stay untouched

When `subcore deploy` installs a mod into `Mods/`, it stages the files cleanly, swaps the folder atomically, and writes a `.subcore-deploy.json` ownership marker inside the deployed copy. On future deploys, Subcore checks that marker and refuses to overwrite any folder it did not create (or a folder belonging to a different mod) unless you explicitly pass `--takeover`.

Even with `--takeover`, Subcore will never delete a folder containing a `.git` repository or your mod's source directory.

### Workspace boundary (`projects_dir` and linked git worktrees)

Autonomous MCP operations stay strictly inside your configured `projects_dir` (after resolving symlinks and relative segments) and honor `ignore_projects`.

External git worktrees (such as the worktree threads created by T3 Code) are supported without weakening that boundary: Subcore permits an external worktree only after verifying bidirectional `.git` pointers proving the worktree belongs to a real git repository inside `projects_dir` that is not in `ignore_projects`.

### Host configs are backed up before every edit

Before `subcore install` or `subcore uninstall` edits any AI host config file, Subcore writes a timestamped backup right next to the original (`<config>.bak.<YYYYMMDD-HHMMSS>`) and replaces the file atomically via a temporary file rename. You can inspect or restore the exact pre-edit copy at any time.

### Inert-by-default `Subcore.Link` bridge

`Subcore.Link` stays completely dormant during normal RimWorld play. When you launch RimWorld through Steam, `Subcore.Link` sees no session variables and returns immediately without opening a listener or touching game state.

It activates only when `subcore launch` passes `SUBCORE_LINK=1` and `SUBCORE_LINK_SOCKET` pointing to a fresh, per-launch Unix domain socket:

- **Linux:** created inside a `0700` (owner-only) directory with `0600` (owner read/write only) permissions on the socket file.
- **Windows:** created as a local Unix domain socket under your user-scoped `%LOCALAPPDATA%\subcore\run` folder (falling back to a short per-user temp directory when needed to stay within the OS socket path limit).

`Subcore.Link` never opens a TCP port or listens on the network.

### AI permission controls

Every Subcore MCP tool declares standard MCP safety annotations (`readOnlyHint` and `destructiveHint`) so your AI client can separate safe lookups from state-changing actions:

- **Read-only tools** (`subcore_src`, `subcore_def`, `subcore_harmony`, `subcore_log`, `subcore_status`, `subcore_diff`, `subcore_verify`, `subcore_capture`, `subcore_link_read`) declare `readOnlyHint: true` and `destructiveHint: false`, so you can auto-approve them comfortably.
- **State-changing tools** (`subcore_dev`, `subcore_project`, `subcore_link_act`, `subcore_scenario`, `subcore_config`) declare `readOnlyHint: false` (and `destructiveHint: true` where they modify files, processes, or live colony state) so your client can ask before builds, launches, or in-game actions.

In addition, high-impact slash commands `/adopt` and `/publish` are marked user-only (`disable-model-invocation: true`). An AI assistant cannot run repository migrations or release staging unless you invoke them yourself.

### Manual-only Steam Workshop uploads

`subcore publish` runs pre-flight checks, strips development-only files (such as `.subcore-deploy.json`, `subcore.json`, `Source/`, `Tests/`, `Scenarios/`, `docs/`, and `.git`), stages a clean release folder and archive, and prints a manual upload checklist. You always perform the actual Steam Workshop upload yourself. Subcore never asks for, stores, or touches your Steam credentials.

### No game files shipped

Subcore never bundles or redistributes RimWorld DLLs, decompiled C# code, XML defs, or art assets. Every symbol index and def database is built locally from your own RimWorld installation and kept inside your local Subcore cache.

## Where to go next

- Look up every CLI flag, subcommand, and MCP tool in the [Command cheat sheet](08-command-cheat-sheet.md).
- Fix a path, host, or launch issue in [Troubleshooting](09-troubleshooting.md).
- New to Subcore? Start with [Getting started](01-getting-started.md), [The complete guide](02-complete-guide.md), or [Build your first mod](04-your-first-mod.md).
