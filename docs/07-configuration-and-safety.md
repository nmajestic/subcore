---
description: "Configure Subcore's global and per-mod settings, environment variables, and understand the safety boundaries that protect your saves, mods, and Workshop."
---

# Configuration and safety

Subcore is designed to work out of the box with sensible defaults, and to stay strictly inside clear boundaries on your machine. When you do want to customize paths, test mod lists, or AI host locations, everything lives in plain JSON files with strict validation so typos fail loudly instead of silently doing the wrong thing.

This guide covers what you can configure and how Subcore protects your RimWorld saves, installed mods, git repositories, host configs, and Steam Workshop releases.

## Global configuration (`config.json`)

Subcore reads its optional global configuration from:

- **Linux:** `~/.config/subcore/config.json` (or `$XDG_CONFIG_HOME/subcore/config.json` when `XDG_CONFIG_HOME` is set)
- **Windows:** `%APPDATA%\subcore\config.json` (typically `C:\Users\<you>\AppData\Roaming\subcore\config.json`)

Every field is optional—if `config.json` does not exist, Subcore behaves the same as with an empty file. All keys use `snake_case`. Comments and trailing commas are accepted when reading, and unknown keys raise an error so a misspelled option never goes unnoticed.

### Global settings reference

| Key | Type | What it controls |
| --- | --- | --- |
| `game_dir` | string | Path to your RimWorld installation folder. |
| `mods_dir` | string | Folder where `subcore deploy` copies built mods. Defaults to `<game_dir>/Mods`. |
| `projects_dir` | string | Root folder holding your mod repositories. Defaults to `~/Projects`. |
| `docs_site_path` | string | Path to a local documentation site repository or folder for mod docs syncing. |
| `ignore_projects` | string[] | Folder names (or paths relative to `projects_dir`) excluded from `subcore deploy --all` and linked worktree access. |
| `profiles` | object | Named test setups, each containing a `mods` array of RimWorld package IDs to load alongside the mod under test. |
| `mcp_command` | string | Explicit executable path for `subcore-mcp`, overriding automatic discovery during `subcore install` and `subcore doctor`. |
| `hosts` | object | Per-host overrides (`binary`, `plugin_dir`, `config_file`) for supported AI clients. |

#### About `profiles`

Each entry under `profiles` defines an isolated test environment with extra mods loaded on top of the mod you are testing (see [Scenarios and compatibility](06-scenarios-and-compatibility.md) for testing with compatibility mod lists):

- Profile names must start with a lowercase letter or digit and contain only lowercase letters, digits, `-`, and `_`.
- Only the `default` profile works for launches and scenarios without being declared in `config.json`. Passing an undefined profile name is an error, so a typo can never silently run a test without the extra mods you expected. (Note: `subcore compat` also includes three built-in matrix presets—`core-only`, `all-dlc`, and `harmony`—automatically.)

#### About `hosts`

If an AI client is installed in a non-standard location, you can override its paths under `hosts` using any of these keys:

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

For `game_dir`, `mods_dir`, and `projects_dir`, Subcore resolves paths in four steps, stopping at the first source that is set:

1. **CLI flags:** `--game-dir`, `--mods-dir`, `--projects-dir`
2. **Environment variables:** `SUBCORE_GAME_DIR`, `SUBCORE_MODS_DIR`, `SUBCORE_PROJECTS_DIR`
3. **Global config file:** `game_dir`, `mods_dir`, `projects_dir` in `config.json`
4. **Auto-detection:** Steam library detection for RimWorld, `<game_dir>/Mods` for mods, and `~/Projects` for projects

If a higher-priority source is explicitly set to a path that does not exist (or is not a valid RimWorld install), Subcore stops with an error instead of quietly falling through to a lower-priority folder you did not ask for.

### Checking and editing configuration

- **From the terminal:** Run `subcore config` to see the exact path Subcore resolved for each folder and where that value came from (add `--json` for structured output).
- **From an AI assistant:** Use the `subcore_config` MCP tool with `action="get"` to inspect resolved paths and profiles, or `action="set"` to update `game_dir`, `mods_dir`, `projects_dir`, or add and remove entries in `profiles`. Passing an empty string (`""`) for a path clears its saved override so auto-detection takes over again.

See the [Command cheat sheet](08-command-cheat-sheet.md) for the full list of CLI flags and MCP actions.

## Per-mod configuration (`subcore.json`) and opt-in `t3.json`

### Optional `subcore.json`

You can place an optional `subcore.json` file in a mod repository's root to customize how Subcore builds, deploys, documents, or tests that specific mod. Like `config.json`, all fields are optional, keys are `snake_case`, and unknown keys are rejected.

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

If you use T3 Code, you can pass `--t3` to `subcore new`, `subcore adopt`, `subcore agents init`, or `subcore agents sync` to generate or update a `t3.json` preset in the mod repository root.

The preset configures T3 Code to open threads in isolated git worktrees (`"defaultThreadEnvMode": "worktree"`) and adds four convenience scripts:

- **Build & Check** — `subcore check`
- **Deploy & Launch** — `subcore deploy --launch`
- **Run Scenarios** — `subcore scenario run`
- **Hot Reload** — `subcore deploy --watch --hot-reload`

When `t3.json` already exists, Subcore merges non-destructively: your existing top-level properties and custom scripts are preserved, and only missing preset scripts are appended. See [Working with AI assistants](03-working-with-ai-assistants.md) for more on host integrations.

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

Subcore is built so you can iterate rapidly—including with autonomous AI assistants—without risking your personal RimWorld saves, other installed mods, source repositories, or Steam Workshop listings.

### Your real RimWorld saves and mod list stay untouched

Every `subcore launch` runs RimWorld inside an isolated profile directory under Subcore's cache folder (`~/.cache/subcore/profiles/<name>` on Linux, `%LOCALAPPDATA%\subcore\cache\profiles\<name>` on Windows). Each profile gets its own `ModsConfig.xml`, `Prefs.xml`, saves, and `Player.log`. Your personal RimWorld colonies, player settings, and normal play mod list are never modified. See [Live testing and debugging](05-live-testing-and-debugging.md) for how test launches work day to day.

### Your other installed mods stay untouched

When `subcore deploy` installs a mod into `Mods/`, it stages the files cleanly and swaps the folder atomically while writing a `.subcore-deploy.json` ownership marker inside the deployed copy. On future deploys, Subcore checks that marker and refuses to overwrite any folder it did not create—or a folder belonging to a different mod—unless you explicitly pass `--takeover`.

Even if you pass `--takeover`, Subcore will never delete a folder that contains a `.git` repository or your mod's source directory.

### Workspace boundary (`projects_dir` and linked git worktrees)

Autonomous MCP operations stay strictly inside your configured `projects_dir` (after resolving symlinks and relative segments) and respect `ignore_projects`.

External git worktrees—such as the worktree threads created by T3 Code—are supported without relaxing that boundary: Subcore allows an external worktree only after verifying bidirectional `.git` pointers proving that the worktree belongs to a real git repository inside `projects_dir` that is not listed in `ignore_projects`.

### Host configs are backed up before any edit

Before `subcore install` or `subcore uninstall` edits any AI host configuration file, Subcore saves a timestamped backup next to the original file (`<config>.bak.<YYYYMMDD-HHMMSS>`) and writes the updated file atomically via a temporary file rename. If you ever want to inspect or restore a previous host configuration, the exact pre-edit copy is right beside it.

### Inert-by-default Link bridge

`Subcore.Link` is completely dormant during normal RimWorld play. If you launch RimWorld normally through Steam, `Subcore.Link` sees that no session variables are set and immediately returns without starting a listener or touching anything.

It activates only when `subcore launch` explicitly passes `SUBCORE_LINK=1` and `SUBCORE_LINK_SOCKET` pointing to a fresh, per-launch Unix domain socket:

- **Linux:** Created inside a `0700` (owner-only) directory with `0600` (owner read/write only) permissions on the socket file itself.
- **Windows:** Created as a local Unix domain socket under your user-scoped `%LOCALAPPDATA%\subcore\run` directory (falling back to a short per-user temp directory if needed to stay under the OS socket path length limit).

Subcore Link never opens a TCP port or listens on the network.

### AI permission controls

Every Subcore MCP tool declares standard MCP safety annotations (`readOnlyHint` and `destructiveHint`) so your AI client can distinguish safe lookups from state-changing actions:

- **Read-only tools** (`subcore_src`, `subcore_def`, `subcore_harmony`, `subcore_log`, `subcore_status`, `subcore_diff`, `subcore_verify`, `subcore_capture`, `subcore_link_read`) have `readOnlyHint: true` and `destructiveHint: false`, so you can safely auto-approve them if you like.
- **Mutating tools** (`subcore_dev`, `subcore_project`, `subcore_link_act`, `subcore_scenario`, `subcore_config`) declare `readOnlyHint: false` (and `destructiveHint: true` where they modify files, processes, or live game state) so your client can prompt before builds, launches, or in-game actions.

In addition, high-impact slash commands `/adopt` and `/publish` are marked user-only (`disable-model-invocation: true`). An AI assistant cannot run repository migrations or release prep unless you invoke them yourself.

### Manual-only Steam Workshop uploads

`subcore publish` runs pre-flight checks, strips development-only files (such as `.subcore-deploy.json`, `subcore.json`, `Source/`, `Tests/`, `Scenarios/`, `docs/`, and `.git`), packages a clean release folder or archive, and prints a final checklist. You always perform the actual Steam Workshop upload yourself. Subcore never asks for, stores, or touches your Steam credentials and will never upload anything automatically.

### No game files shipped

Subcore never bundles or redistributes RimWorld DLLs, decompiled C# code, XML defs, or art assets. Every code index and def database is generated locally from your own installed copy of RimWorld and kept strictly inside your local Subcore cache.

## Next steps

- Need a quick lookup of flags, subcommands, and MCP tools? See the [Command cheat sheet](08-command-cheat-sheet.md).
- Running into a path, host, or launch error? Check [Troubleshooting](09-troubleshooting.md).
- New to Subcore? Start with [Getting started](01-getting-started.md), the [Complete guide](02-complete-guide.md), or [Your first mod](04-your-first-mod.md).
