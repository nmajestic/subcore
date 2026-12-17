---
title: "Configuration and safety"
description: "Configure Subcore's paths, test profiles, AI hosts, role-based model routing, and parallel work, and understand the safety boundaries that protect your saves, mods, and Workshop."
sidebar:
  order: 7
  label: Configuration and safety
---

This guide explains how to customize Subcore's paths, test profiles, AI host overrides, role-based model routing, and parallel work using the interactive configuration screen, plain JSON files, or environment variables, and walks through the safety boundaries that keep your personal saves, installed mods, git repos, and Steam Workshop releases protected.

## Global configuration (`config.json`)

Subcore reads its optional global configuration from:

- **Linux:** `~/.config/subcore/config.json` (or `$XDG_CONFIG_HOME/subcore/config.json` when `XDG_CONFIG_HOME` is set)
- **Windows:** `%APPDATA%\subcore\config.json` (typically `C:\Users\<you>\AppData\Roaming\subcore\config.json`)

Every field is optional. If `config.json` does not exist, Subcore behaves the same as with an empty file. All keys use `snake_case`, JSON comments and trailing commas are accepted, and unknown keys raise an error so typos fail loudly instead of being silently ignored.

### Interactive configuration screen (`subcore config`)

Subcore includes a full-screen interactive terminal interface for inspecting and editing your settings without hand-editing JSON.

- **Interactive in a terminal, plain text in scripts:** Running `subcore config` in an interactive terminal opens the configuration screen. When stdout or stdin is piped, or when you pass `--json`, it automatically falls back to `subcore config show` output so scripts, CI, and AI assistants never hang. `subcore config show` always prints plain output, even in a terminal.
- **Global and per-mod modes:** Run `subcore config` to edit global `config.json`, or `subcore config --mod <path>` to open the focused editor for one mod's `subcore.json` (folder, solution, `extra_files`, `docs_slug`, `test_profile`, and per-mod `models` overrides alongside inherited global values).

#### Global tabs

| Tab | What you can configure |
| --- | --- |
| **Model Roles** | Toggle opt-in `models.enabled` (default `false`) across three views: **Templates** (pick a plan, choose a model for each job from a dropdown, then press **Use this template**; **Custom** starts with every job empty), **Roles** (model, thinking level, fallback, and file access for each role), and **Aliases** (reusable model names). Model dropdowns use a built-in list, add models found in Codex, OpenCode, or T3 Code files on the same computer, and offer **Type a model ID…** for anything else. |
| **Paths** | Edit `game_dir`, `mods_dir`, `projects_dir`, `docs_site_path`, and `ignore_projects`; see where each resolved path came from (`auto-detected`, `env`, or `config.json`), press `r` (or **Reset**) to fall back to auto-detect, and check live RimWorld 1.7 install badges (version and Steam build). |
| **Test Profiles** | Create, rename, and delete named `profiles` with inline name validation, and manage each profile's `mods` package ID list using a picker scanned from `mods_dir` or manual entry. |
| **AI Hosts** | Check detection and sync status across all 9 supported AI hosts, edit `mcp_command` and per-host overrides (`binary`, `plugin_dir`, `config_file`) with reset-to-default, and sync updated host configs directly from the screen. |

#### Keybindings

| Key | What it does |
| --- | --- |
| `Tab` | Move focus between controls. |
| Arrow keys | Navigate items and lists. |
| `Alt+Left` / `Alt+Right` or `1` to `4` | Switch between the 4 global tabs. |
| `s` / `Ctrl+S` | Save changes atomically. |
| `S` (`Shift+S`) | Save and sync AI hosts (global mode) or update `AGENTS.md` (`--mod` mode). |
| `q` / `Ctrl+Q` | Quit (prompts to save or discard if you have unsaved changes). |
| `Ctrl+C` | Exit immediately and restore the terminal cleanly. |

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
| `models` | object | Opt-in role-based model routing, aliases, reasoning effort levels, fallbacks, and parallel work (`"enabled": false` by default). |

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
      "plugin_dir": "/home/alex/.claude/skills/subcore"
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

- **From your terminal:** Run `subcore config` in a terminal to open the interactive configuration screen (or `subcore config --mod <path>` for a specific mod), or run `subcore config show` to print the resolved path for each folder and which source provided it (add `--json` for structured output).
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
| `models` | object | Per-mod role routing and parallel-work overrides (`enabled`, `parallel`, `aliases`, `roles`) merged over global `config.json` settings. |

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

## Role-based model routing

Subcore's `models` section lets you route each of the [11 specialist helpers](03-working-with-ai-assistants.md#11-specialist-helpers-subagents) to a specific provider, model, reasoning effort level, and fallback target.

- **Opt-in by default (`"enabled": false`):** Until you set `"enabled": true` (or run `subcore config roles enable`), Subcore adds zero extra prompt tokens, zero `model:` frontmatter overrides, and zero routing tables. Every helper simply inherits your active chat model with no surprise spend.
- **Layered precedence (`mod > global > inherit`):** Per-mod settings in `subcore.json` override global `config.json` settings for that repository, while any unconfigured role inherits your current session model.

### Configuration schema (`models`)

Both `config.json` (`models`) and `subcore.json` (`models`) share the same `snake_case` structure:

| Field | Scope | What it controls |
| --- | --- | --- |
| `enabled` | Global / Mod | Enables (`true`) or disables (`false`) role routing. Defaults to `false`. |
| `parallel` | Global / Mod | Optional parallel-work setting (`enabled`, `max_agents`). Works even when `models.enabled` is `false`. |
| `aliases` | Global / Mod | Named reusable targets. Each alias sets `provider`, `model`, `tier`, and/or `effort` (or `use` to point to another alias). |
| `roles` | Global / Mod | Per-role bindings keyed by role name (`architect`, `implementer`, `designer`, `artist`, `navigator`, `researcher`, `reviewer`, `triager`, `runner`, `migrator`, `publisher`, or custom roles). |

Each entry under `roles` accepts:

- **Target selection (pick one):** Either `"use": "<alias>"` to reference an alias, **or** an inline target using `provider`, `model`, `tier` (`fast`, `balanced`, `deep`, `inherit`), and/or `effort` (`none`, `low`, `medium`, `high`, `xhigh`, `max`, `ultrathink`).
  > **Note:** `use` cannot be combined with `provider`, `model`, or `tier` on the same object, **but it CAN be combined with `effort`** on roles, aliases, and fallbacks (for example `{ "use": "neon", "effort": "xhigh" }`). That lets you define one shared alias and reuse it across multiple roles at different thinking levels.
- **`fallback` (optional):** A string alias name (e.g. `"fallback": "fast_low"`), an alias-with-effort object (`{ "use": "<alias>", "effort": "<level>" }`), or an inline target object (`provider`, `model`, `tier`, `effort`) used when the primary provider or model is unavailable.
- **`read_only` (optional boolean):** Overrides whether a role is read-only. Note that `architect` is **strictly read-only**: Subcore enforces `read_only: true` and rejects `"read_only": false` for `architect`.

#### Per-mod override example (`subcore.json`)

A graphics-heavy mod can override just `artist` and `designer` locally while inheriting all global aliases and other role bindings:

```json
{
  "folder": "RimPaintings",
  "models": {
    "roles": {
      "artist": {
        "use": "deep",
        "fallback": "balanced"
      },
      "designer": {
        "provider": "claude",
        "model": "opus",
        "effort": "high"
      }
    }
  }
}
```

### How routing compiles across AI hosts

Every assistant gets your role list from the MCP server instructions. When `subcore-mcp` starts, it reads your global routing and tells the assistant each role's model, thinking level, and fallback. Restart assistants that are already running after you change a role.

When you run `subcore install` or `subcore config roles ... --sync`, Subcore also compiles your resolved routing into each installed host's native format:

- **Claude Code / Claude Desktop / T3 Claude agents:** Writes `model:` and `effort:` frontmatter onto generated specialist agent definitions, mapping tiers (`fast` → `haiku`, `balanced` → `sonnet`, `deep` → `opus`) or explicit Claude models. The thinking level `ultrathink` becomes `max`, and `none` is left out.
- **T3 Code:** Renders a compact `## Role Routing` table into the rules it syncs to each provider so the coordinator passes each role's target, `effort` (mapped to `thought_level` for Antigravity and `effort` for Claude/Codex in `delegate_task` `target.options`), fallback, and `ro`/`rw` bounds into `delegate_task`.
- **Antigravity:** Maps `fast` → `flash`, `balanced`/`deep` → `pro`, `inherit` → `inherit`, and normalizes explicit Gemini/Antigravity model IDs to Antigravity's native agent tiers (`flash_lite`, `flash`, `pro`, `inherit`) while T3 Code's `## Role Routing` table keeps full model IDs for `delegate_task`.
- **OpenCode:** Populates `agent.subcore-*` entries in OpenCode's configuration.
- **Codex CLI:** Renders the routing table into `~/.codex/AGENTS.md`.
- **Repo `AGENTS.md`:** Includes compact per-mod overrides in the Subcore-managed block whenever `subcore.json` defines `models`. These override the global role list for that mod.

#### Roles set to another provider

An agent file can only hold a model from its own provider. When a role is set to another one, the Claude and Antigravity agent files name the real target and tell the assistant to start it with `delegate_task`, T3 Code's tool for starting another provider's model.

Without `delegate_task`, an assistant can only use its own provider, so the fallback applies. With the **Claude + Antigravity** template in Claude Code on its own, for example, `implementer` runs on its backup, `sonnet`. If the fallback is from another provider too, the role runs on your session's model.

### Editing model roles in the config screen

Run `subcore config` to open the configuration screen. Its first tab, **Model Roles**, has three views:

- **Templates:** Pick a plan, choose a model for each job from a dropdown, then press **Use this template**. **Custom** starts with every job empty; any job left on the session model inherits it.
- **Roles:** Set the model, thinking level, what to use if that model is unavailable (fallback), and file access (`read_only`) for each role. Choices apply to the draft at once and are written to disk when you save.
- **Aliases:** Short names for models that roles point at.

The model dropdowns use a list built into Subcore, so they work with no other tool installed. Models found in Codex, OpenCode, or T3 Code files on the same computer are added to the list automatically. Choose **Type a model ID…** to enter anything not on the list.

The same dropdowns are used when editing a single mod with `subcore config --mod <path>`.

### Managing routing via CLI, Doctor, and MCP

- **Inspect resolved config:** Run `subcore config show` (or `subcore config roles show`, adding `--mod <path>` for a specific mod or `--json` for structured output).
- **Toggle and edit from the terminal** (supports `--thinking` as an alias for `--effort`, `--fallback-thinking` as an alias for `--fallback-effort`, and `--clear-effort` / `--clear-thinking` to remove a per-role thinking override):
  ```bash
  subcore config roles enable --sync
  subcore config roles disable --sync
  subcore config roles alias neon --provider antigravity --model gemini-4-neon
  subcore config roles alias hydrogen --provider antigravity --model gemini-4-hydrogen
  subcore config roles set architect --use neon --thinking xhigh --fallback hydrogen --fallback-thinking medium --sync
  subcore config roles set reviewer --thinking high --sync
  subcore config roles set reviewer --clear-thinking --sync
  subcore config roles set implementer --provider codex --model gpt-6.1-sol --effort medium --mod . --sync
  subcore config roles reset implementer --mod . --sync
  ```
  You can update `--thinking` / `--effort` independently on an existing alias-backed role without re-specifying `--use` or `--provider`.
- **Verify with Doctor:** Run `subcore doctor` to check for missing providers, invalid fallbacks, or host bundle drift after editing `models`.
- **Read-only MCP inspection:** AI assistants can inspect resolved role bindings via `subcore_config(action="get")`, but `models` is **intentionally non-mutable via MCP** (`action="set"` cannot modify routing or `read_only` bounds) so an assistant can never escalate its own model tier or relax a read-only boundary.

### Built-in templates

The easiest way to start is `subcore config` → **Model Roles** → **Templates**. Each template fills a few jobs with a model, and you can swap any of them from a dropdown before you press **Use this template**:

| Template | What each job uses |
| --- | --- |
| **Claude + Antigravity** | Deep: `opus`. Code: `gemini-4-neon`. Fast: `gemini-4-hydrogen`. Backup: `sonnet`. Backup, fast: `haiku`. |
| **Claude Max + Antigravity** | Deep: `fable`. Code: `gemini-4-neon`. Design: `opus`. Fast: `gemini-4-hydrogen`. Backup: `sonnet`. |
| **Claude Only (Pro)** | Main: `sonnet`. Fast: `haiku`. Saves usage. |
| **Claude Only (Max)** | Deep: `opus`. Balanced: `sonnet`. Fast: `haiku`. Quality first. |
| **Antigravity Only** | Deep: `gemini-4-neon`. Fast: `gemini-4-hydrogen`. |
| **Claude + Codex** | Deep: `opus`. Balanced: `sonnet`. Fast: `haiku`. Code: `gpt-6.1-sol`. Code, fast: `gpt-6-luna`. |
| **Claude + Codex + Antigravity** | Deep: `opus`. Code: `gpt-6.1-sol`. Design: `gemini-4-neon`. Fast: `gemini-4-hydrogen`. |
| **OpenCode / BYOK** | Deep: `anthropic/claude-opus-5-5`. Balanced: `openai/gpt-6.1-sol`. Fast: `openai/gpt-6-luna`. |
| **Custom** | Deep, Balanced, and Fast start empty. Fill in the ones you want. |

**Claude + Antigravity** is the suggested default whenever both providers are set up, even if Codex is too. Every role has a backup from the other plan, so a used-up plan does not stop the work. The exception is `reviewer`: its backup is `sonnet`, so the model that wrote the code does not review it.

**Claude Max + Antigravity** uses more of a larger Claude plan. `fable` plans and reviews, `gemini-4-neon` writes and migrates code, and lookups think at `medium` instead of `low`. Every role has a backup from the other plan, and `reviewer` never shares a model with `implementer`, even when both are on their backups. If your Claude plan limits Fable separately and you reach that limit, lower `architect` to `medium`.

The template screen lists which roles belong to each job. A job left on the session model gets no alias, and its roles keep using the model your assistant is running.

OpenCode model IDs are `provider/model`, so OpenRouter and local models work too, for example `openrouter/google/gemini-2.5-flash` or `ollama/qwen3-coder:30b`.

### Starter JSON

You can also put a `"models"` block in `~/.config/subcore/config.json` (or `%APPDATA%\subcore\config.json` on Windows) yourself, then run `subcore install`. These three are what the templates write.

#### Claude + Antigravity

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "deep": { "provider": "claude", "model": "opus", "tier": "deep", "effort": "high" },
      "code": { "provider": "antigravity", "model": "gemini-4-neon", "tier": "deep", "effort": "high" },
      "fast": { "provider": "antigravity", "model": "gemini-4-hydrogen", "tier": "fast", "effort": "low" },
      "backup": { "provider": "claude", "model": "sonnet", "tier": "balanced", "effort": "medium" },
      "backup_fast": { "provider": "claude", "model": "haiku", "tier": "fast", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "deep", "effort": "xhigh", "fallback": "code" },
      "reviewer": { "use": "deep", "effort": "high", "fallback": "backup" },
      "designer": { "use": "deep", "effort": "medium", "fallback": "code" },
      "artist": { "use": "deep", "effort": "high", "fallback": "code" },
      "migrator": { "use": "deep", "effort": "high", "fallback": "code" },
      "implementer": { "use": "code", "effort": "high", "fallback": "backup" },
      "triager": { "use": "code", "effort": "medium", "fallback": "backup" },
      "runner": { "use": "fast", "effort": "medium", "fallback": "backup_fast" },
      "publisher": { "use": "fast", "effort": "low", "fallback": "backup_fast" },
      "navigator": { "use": "fast", "effort": "low", "fallback": "backup_fast" },
      "researcher": { "use": "fast", "effort": "low", "fallback": "backup_fast" }
    }
  }
}
```

#### Claude Only (Max)

**OpenCode / BYOK** and **Custom** use the same `roles` block with other aliases.

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "deep": { "provider": "claude", "model": "opus", "tier": "deep", "effort": "high" },
      "balanced": { "provider": "claude", "model": "sonnet", "tier": "balanced", "effort": "medium" },
      "fast": { "provider": "claude", "model": "haiku", "tier": "fast", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "deep", "effort": "xhigh", "fallback": "balanced" },
      "reviewer": { "use": "deep", "effort": "high", "fallback": "balanced" },
      "designer": { "use": "deep", "effort": "high", "fallback": "balanced" },
      "artist": { "use": "deep", "effort": "high", "fallback": "balanced" },
      "migrator": { "use": "deep", "effort": "high", "fallback": "balanced" },
      "implementer": { "use": "balanced", "effort": "high", "fallback": "fast" },
      "runner": { "use": "balanced", "effort": "medium", "fallback": "fast" },
      "triager": { "use": "balanced", "effort": "medium", "fallback": "fast" },
      "publisher": { "use": "balanced", "effort": "medium", "fallback": "fast" },
      "navigator": { "use": "fast", "effort": "low" },
      "researcher": { "use": "fast", "effort": "low" }
    }
  }
}
```

#### Claude + Codex + Antigravity

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "deep": { "provider": "claude", "model": "opus", "tier": "deep", "effort": "high" },
      "code": { "provider": "codex", "model": "gpt-6.1-sol", "tier": "balanced", "effort": "medium" },
      "design": { "provider": "antigravity", "model": "gemini-4-neon", "tier": "deep", "effort": "high" },
      "fast": { "provider": "antigravity", "model": "gemini-4-hydrogen", "tier": "fast", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "deep", "effort": "xhigh", "fallback": "design" },
      "reviewer": { "use": "deep", "effort": "high", "fallback": "code" },
      "implementer": { "use": "code", "effort": "medium", "fallback": "fast" },
      "migrator": { "use": "code", "effort": "high", "fallback": "design" },
      "runner": { "use": "code", "effort": "low", "fallback": "fast" },
      "artist": { "use": "design", "effort": "high", "fallback": "deep" },
      "designer": { "use": "design", "effort": "high", "fallback": "deep" },
      "navigator": { "use": "fast", "effort": "low", "fallback": "code" },
      "researcher": { "use": "fast", "effort": "low", "fallback": "code" },
      "triager": { "use": "fast", "effort": "medium", "fallback": "code" },
      "publisher": { "use": "fast", "effort": "low", "fallback": "code" }
    }
  }
}
```

## Parallel work

Parallel work tells your AI assistants to always split work across multiple subagents without being asked, for small tasks as well as big ones. The assistant does only single steps itself. Each writing subagent works only on its own files, while `build`, `deploy`, `launch`, and `scenario` runs still happen one at a time so test games and builds do not collide.

- **Off by default:** Parallel work is disabled until you turn it on. Running more subagents at once uses more tokens.
- **Works with model routing off:** You do not need `models.enabled: true` to use parallel work.
- **Agent limit (`max_agents`):** Accepts `2` to `16` concurrent subagents (default `4`).
- **Apply changes:** Pass `--sync`, or run `subcore install` for the global setting and `subcore agents sync` for one mod, so your assistants pick it up. Restart assistants that are already running. It is an instruction to the assistant: one that has no subagents carries on as before.

```bash
subcore config parallel                           # show current setting
subcore config parallel on --sync                 # turn on (default 4 subagents)
subcore config parallel on --max 6 --sync         # turn on with up to 6 subagents
subcore config parallel off --sync                # turn off
subcore config parallel on --max 2 --mod . --sync # override for one mod
subcore config parallel inherit --mod . --sync    # fall back to the global setting
```

Equivalent JSON in `config.json` (or `subcore.json` for a single mod):

```json
{
  "models": {
    "parallel": {
      "enabled": true,
      "max_agents": 4
    }
  }
}
```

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

- **Read-only tools** (`subcore_src`, `subcore_def`, `subcore_harmony`, `subcore_log`, `subcore_status`, `subcore_diff`, `subcore_verify`) declare `readOnlyHint: true` and `destructiveHint: false`, so you can auto-approve them comfortably.
- **Live-inspection and capture tools** (`subcore_link_read`, `subcore_capture`) declare `readOnlyHint: false` and `destructiveHint: false`: `subcore_link_read` attaches temporary Harmony patches for `trace` and executes live expressions for `eval`, while `subcore_capture` writes `.png` files inside your configured `projects_dir` or Subcore's capture cache (and repositions the camera for `map`).
- **State-changing tools** (`subcore_dev`, `subcore_project`, `subcore_link_act`, `subcore_scenario`, `subcore_config`) declare `readOnlyHint: false` (and `destructiveHint: true` where they modify files, processes, or live colony state) so your client can ask before builds, launches, or in-game actions. `subcore_project(action="adopt")` previews changes by default (`dry_run` defaults to `true`) and requires an explicit `dry_run: false` to apply.

In addition, high-impact slash commands `/adopt` and `/publish` are marked user-only (`disable-model-invocation: true`). An AI assistant cannot run repository migrations or release staging unless you invoke them yourself.

### Manual-only Steam Workshop uploads

`subcore publish` runs pre-flight checks, strips development-only files (such as `.subcore-deploy.json`, `subcore.json`, `Source/`, `Tests/`, `Scenarios/`, `docs/`, and `.git`), stages a clean release folder and archive, and prints a manual upload checklist. You always perform the actual Steam Workshop upload yourself. Subcore never asks for, stores, or touches your Steam credentials.

### No game files shipped

Subcore never bundles or redistributes RimWorld DLLs, decompiled C# code, XML defs, or art assets. Every symbol index and def database is built locally from your own RimWorld installation and kept inside your local Subcore cache.

## Where to go next

- Look up every CLI flag, subcommand, and MCP tool in the [Command cheat sheet](08-command-cheat-sheet.md).
- Fix a path, host, or launch issue in [Troubleshooting](09-troubleshooting.md).
- New to Subcore? Start with [Getting started](01-getting-started.md), [The complete guide](02-complete-guide.md), or [Build your first mod](04-your-first-mod.md).
