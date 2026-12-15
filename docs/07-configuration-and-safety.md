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

### Interactive configuration TUI (`subcore config`)

Subcore includes a full-screen `Hex1b` terminal UI for inspecting and editing configuration without hand-editing JSON:

- **Smart TTY dispatch:**
  - On an interactive terminal (TTY with stdin and stdout not redirected, and without `--json`), `subcore config` launches the interactive TUI.
  - In non-interactive or piped contexts, or when `--json` is passed, `subcore config` automatically falls back to `subcore config show` output so scripts, CI, and AI agents never hang.
  - `subcore config show` **always** prints the non-interactive summary, even on a TTY.
  - `subcore config --mod <path>` launches the focused per-mod `subcore.json` TUI on a TTY (or prints a non-interactive mod summary when piped or with `--json`).
- **4 Global Tabs (strictly scoped to configuration):**
  1. **Model Roles:** Opt-in master `models.enabled` toggle (default `false`), user-triggered AI plan-combo starter templates annotated against detected providers (never auto-applied), Aliases editor with referential-integrity warnings, Roles table for all 11 built-in + custom roles (`architect` enforced read-only), per-role thinking level (`effort`) picker (`none|low|medium|high|xhigh|max|ultrathink` + alias default, even on shared aliases), fallback editor, and live provider/fallback diagnostics.
  2. **Paths:** Edit `game_dir`, `mods_dir`, `projects_dir`, `docs_site_path`, and `ignore_projects`; view resolved sources (`auto-detected`, `env`, `config.json`), reset any path to auto-detect with `r` (or the Reset button), and check live directory + RimWorld 1.7 `GameInstall.Read` validation badges (version + Steam build).
  3. **Test Profiles:** Create, rename, and delete named `profiles` (enforcing lowercase/digit/`-`/`_` naming inline), and edit `mods` package ID lists via an interactive picker scanned from `mods_dir` or manual entry.
  4. **AI Hosts:** Inspect all 9 supported AI hosts with detection and bundle sync/drift status, edit `mcp_command` and per-host overrides (`binary`, `plugin_dir`, `config_file`) with reset-to-default, and run one-key **Save & Sync Hosts** (`S`) directly inside the TUI alongside plain **Save** (`s` / `Ctrl+S`).
- **Per-mod `subcore.json` mode (`subcore config --mod <path>`):** Edit `folder`, `solution`, `extra_files`, `docs_slug`, `test_profile` (picked from configured global `profiles`), and per-mod `models` overrides (showing inherited global targets, thinking levels, and fallbacks alongside mod overrides), with **Save & Sync** (`S`) updating `AGENTS.md`.
- **Keybindings & safety:**
  - `Tab` — Move focus
  - Arrow keys — Navigate items and lists
  - `Alt+Left` / `Alt+Right` or `1`–`4` — Switch between the 4 global tabs
  - `s` / `Ctrl+S` — Save changes atomically
  - `S` (`Shift+S`) — Save & Sync Hosts (global mode) or update `AGENTS.md` (`--mod` mode)
  - `q` / `Ctrl+Q` — Quit (prompts to save or discard if unsaved changes exist)
  - `Ctrl+C` — Exit with clean terminal restoration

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
| `models` | object | Opt-in role-based model routing, aliases, reasoning effort levels, and fallbacks (`"enabled": false` by default). |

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

- **From your terminal:** Run `subcore config` on a TTY to open the interactive configuration TUI (or `subcore config --mod <path>` for a specific mod), or run `subcore config show` to print the resolved path for each folder and which source provided it (add `--json` for structured output).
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
| `models` | object | Per-mod role routing overrides (`enabled`, `aliases`, `roles`) merged over global `config.json` settings. |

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

- **Opt-in by default (`"enabled": false`):** Until you set `"enabled": true` (or run `subcore config roles enable`), Subcore adds zero extra prompt tokens, zero `model:` frontmatter overrides, and zero routing tables—every helper simply inherits your active chat model with no surprise spend.
- **Layered precedence (`mod > global > inherit`):** Per-mod settings in `subcore.json` override global `config.json` settings for that repository, while any unconfigured role inherits your current session model.

### Configuration schema (`models`)

Both `config.json` (`models`) and `subcore.json` (`models`) share the same `snake_case` structure:

| Field | Scope | What it controls |
| --- | --- | --- |
| `enabled` | Global / Mod | Enables (`true`) or disables (`false`) role routing. Defaults to `false`. |
| `aliases` | Global / Mod | Named reusable targets. Each alias sets `provider`, `model`, `tier`, and/or `effort` (or `use` to point to another alias). |
| `roles` | Global / Mod | Per-role bindings keyed by role name (`architect`, `implementer`, `designer`, `artist`, `navigator`, `researcher`, `reviewer`, `triager`, `runner`, `migrator`, `publisher`, or custom roles). |

Each entry under `roles` accepts:

- **Target selection (pick one):** Either `"use": "<alias>"` to reference an alias, **or** an inline target using `provider`, `model`, `tier` (`fast`, `balanced`, `deep`, `inherit`), and/or `effort` (`none`, `low`, `medium`, `high`, `xhigh`, `max`, `ultrathink`).
  > **Note:** `use` cannot be combined with `provider`, `model`, or `tier` on the same object, **but it CAN be combined with `effort`** on roles, aliases, and fallbacks (for example `{ "use": "neon", "effort": "xhigh" }`). That lets you define one shared alias and reuse it across multiple roles at different thinking levels.
- **`fallback` (optional):** A string alias name (e.g. `"fallback": "fast_low"`), an alias-with-effort object (`{ "use": "<alias>", "effort": "<level>" }`), or an inline target object (`provider`, `model`, `tier`, `effort`) used when the primary provider or model is unavailable.
- **`read_only` (optional boolean):** Overrides whether a role is read-only. Note that `architect` is **strictly read-only**—Subcore enforces `read_only: true` and rejects `"read_only": false` for `architect`.

#### Per-mod override example (`subcore.json`)

A graphics-heavy mod can override just `artist` and `designer` locally while inheriting all global aliases and other role bindings:

```json
{
  "folder": "RimPaintings",
  "models": {
    "roles": {
      "artist": {
        "use": "opus_xhigh",
        "fallback": "neon_high"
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

When you run `subcore install` or `subcore config roles ... --sync`, Subcore compiles your resolved routing into each installed host's native format:

- **Claude Code / Claude Desktop / T3 Claude agents:** Writes `model:` frontmatter onto generated specialist agent definitions, mapping tiers (`fast` → `haiku`, `balanced` → `sonnet`, `deep` → `opus`) or explicit Claude models.
- **T3 Code:** Renders a compact `## Role Routing` table into host and repo instructions so the coordinator passes each role's target, `effort` (mapped to `thought_level` for Antigravity and `effort` for Claude/Codex in `delegate_task` `target.options`), fallback, and `ro`/`rw` bounds into `delegate_task`.
- **Antigravity:** Maps `fast` → `flash`, `balanced`/`deep` → `pro`, `inherit` → `inherit`, and normalizes explicit Gemini/Antigravity model IDs to Antigravity's native agent tiers (`flash_lite`, `flash`, `pro`, `inherit`) while T3 Code's `## Role Routing` table keeps full model IDs for `delegate_task`.
- **OpenCode:** Populates `agent.subcore-*` entries in OpenCode's configuration.
- **Codex CLI:** Renders the routing table into `~/.codex/AGENTS.md`.
- **Repo `AGENTS.md`:** Includes compact per-mod overrides in the Subcore-managed block whenever `subcore.json` defines `models`.

### Managing routing via CLI, Doctor, and MCP

- **Inspect resolved config:** Run `subcore config show` (or `subcore config roles show`, adding `--mod <path>` for a specific mod or `--json` for structured output).
- **Toggle and edit from the terminal** (supports `--thinking` as an alias for `--effort`, `--fallback-thinking` as an alias for `--fallback-effort`, and `--clear-effort` / `--clear-thinking` to remove a per-role thinking override):
  ```bash
  subcore config roles enable --sync
  subcore config roles disable --sync
  subcore config roles alias neon --provider antigravity --model gemini-4-neon
  subcore config roles set architect --use neon --thinking xhigh --fallback hydrogen --fallback-thinking medium --sync
  subcore config roles set reviewer --thinking high --sync
  subcore config roles set reviewer --clear-thinking --sync
  subcore config roles set implementer --provider codex --model gpt-5.4 --effort medium --mod . --sync
  subcore config roles reset implementer --mod . --sync
  ```
  You can update `--thinking` / `--effort` independently on an existing alias-backed role without re-specifying `--use` or `--provider`.
- **Verify with Doctor:** Run `subcore doctor` to check for missing providers, invalid fallbacks, or host bundle drift after editing `models`.
- **Read-only MCP inspection:** AI assistants can inspect resolved role bindings via `subcore_config(action="get")`, but `models` is **intentionally non-mutable via MCP** (`action="set"` cannot modify routing or `read_only` bounds) so an assistant can never escalate its own model tier or relax a read-only boundary.

### Copy-paste AI plan-combo starter recipes

Drop any of these `"models"` blocks directly into `~/.config/subcore/config.json` (or `%APPDATA%\subcore\config.json` on Windows), then run `subcore install` (or `subcore agents sync` for repo `AGENTS.md`).

#### 1. Claude-only (Pro — budget-conscious)

Keeps `opus` focused on architecture, UI, and art while `implementer` uses `sonnet` and read-only lookups run on `haiku`:

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "opus_high": { "provider": "claude", "model": "opus", "effort": "high" },
      "sonnet_med": { "provider": "claude", "model": "sonnet", "effort": "medium" },
      "haiku_low": { "provider": "claude", "model": "haiku", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "opus_high", "fallback": "sonnet_med" },
      "designer": { "use": "opus_high", "fallback": "sonnet_med" },
      "artist": { "use": "opus_high", "fallback": "sonnet_med" },
      "reviewer": { "use": "sonnet_med", "fallback": "haiku_low" },
      "implementer": { "use": "sonnet_med", "fallback": "haiku_low" },
      "runner": { "use": "sonnet_med", "fallback": "haiku_low" },
      "migrator": { "use": "sonnet_med", "fallback": "haiku_low" },
      "navigator": { "use": "haiku_low" },
      "researcher": { "use": "haiku_low" },
      "triager": { "use": "haiku_low" },
      "publisher": { "use": "haiku_low" }
    }
  }
}
```

#### 2. Claude-only (Max — quality-first)

Uses `opus` at `xhigh`/`max` reasoning for design, review, UI, and art, `sonnet` at `high` for implementation, and `haiku` for fast lookups:

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "opus_max": { "provider": "claude", "model": "opus", "effort": "max" },
      "opus_xhigh": { "provider": "claude", "model": "opus", "effort": "xhigh" },
      "sonnet_high": { "provider": "claude", "model": "sonnet", "effort": "high" },
      "haiku_med": { "provider": "claude", "model": "haiku", "effort": "medium" }
    },
    "roles": {
      "architect": { "use": "opus_max", "fallback": "sonnet_high" },
      "reviewer": { "use": "opus_xhigh", "fallback": "sonnet_high" },
      "designer": { "use": "opus_xhigh", "fallback": "sonnet_high" },
      "artist": { "use": "opus_xhigh", "fallback": "sonnet_high" },
      "implementer": { "use": "sonnet_high", "fallback": "haiku_med" },
      "runner": { "use": "sonnet_high", "fallback": "haiku_med" },
      "migrator": { "use": "opus_xhigh", "fallback": "sonnet_high" },
      "navigator": { "use": "haiku_med" },
      "researcher": { "use": "haiku_med" },
      "triager": { "use": "sonnet_high", "fallback": "haiku_med" },
      "publisher": { "use": "sonnet_high", "fallback": "haiku_med" }
    }
  }
}
```

#### 3. Antigravity-only

Defines shared aliases (`neon`, `hydrogen`, `agy_fast`) once and overrides `effort` per role so `architect` runs `neon` at `xhigh` while `reviewer`, `designer`, `artist`, and `migrator` reuse `neon` at `high`:

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "neon": { "provider": "antigravity", "model": "gemini-4-neon" },
      "hydrogen": { "provider": "antigravity", "model": "gemini-4-hydrogen" },
      "agy_fast": { "provider": "antigravity", "tier": "fast", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "neon", "effort": "xhigh", "fallback": { "use": "hydrogen", "effort": "medium" } },
      "reviewer": { "use": "neon", "effort": "high", "fallback": { "use": "hydrogen", "effort": "medium" } },
      "designer": { "use": "neon", "effort": "high", "fallback": { "use": "hydrogen", "effort": "medium" } },
      "artist": { "use": "neon", "effort": "high", "fallback": { "use": "hydrogen", "effort": "medium" } },
      "implementer": { "use": "hydrogen", "effort": "medium", "fallback": "agy_fast" },
      "runner": { "use": "hydrogen", "effort": "medium", "fallback": "agy_fast" },
      "migrator": { "use": "neon", "effort": "high", "fallback": { "use": "hydrogen", "effort": "medium" } },
      "navigator": { "use": "agy_fast" },
      "researcher": { "use": "agy_fast" },
      "triager": { "use": "hydrogen", "effort": "medium", "fallback": "agy_fast" },
      "publisher": { "use": "agy_fast" }
    }
  }
}
```

#### 4. Claude + Codex (e.g., via T3 Code)

Pairs Claude `opus` (`xhigh`) for architecture, UI, and art with Codex `gpt-5.4` (`medium`/`high`) for coding, scenarios, and migrations, with cross-provider fallbacks:

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "claude_opus_xhigh": { "provider": "claude", "model": "opus", "effort": "xhigh" },
      "claude_sonnet_med": { "provider": "claude", "model": "sonnet", "effort": "medium" },
      "claude_haiku_low": { "provider": "claude", "model": "haiku", "effort": "low" },
      "codex_high": { "provider": "codex", "model": "gpt-5.4", "effort": "high" },
      "codex_med": { "provider": "codex", "model": "gpt-5.4", "effort": "medium" }
    },
    "roles": {
      "architect": { "use": "claude_opus_xhigh", "fallback": "codex_high" },
      "designer": { "use": "claude_opus_xhigh", "fallback": "claude_sonnet_med" },
      "artist": { "use": "claude_opus_xhigh", "fallback": "claude_sonnet_med" },
      "reviewer": { "use": "codex_high", "fallback": "claude_opus_xhigh" },
      "implementer": { "use": "codex_med", "fallback": "claude_sonnet_med" },
      "runner": { "use": "codex_med", "fallback": "claude_sonnet_med" },
      "migrator": { "use": "codex_high", "fallback": "claude_sonnet_med" },
      "navigator": { "use": "claude_haiku_low", "fallback": "codex_med" },
      "researcher": { "use": "claude_haiku_low", "fallback": "codex_med" },
      "triager": { "use": "codex_med", "fallback": "claude_sonnet_med" },
      "publisher": { "use": "claude_sonnet_med", "fallback": "codex_med" }
    }
  }
}
```

#### 5. Claude + Codex + Antigravity (full T3 Code multi-provider)

Combines all three providers across the 11 roles with explicit cross-provider fallback chains:

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "opus_xhigh": { "provider": "claude", "model": "opus", "effort": "xhigh" },
      "codex_high": { "provider": "codex", "model": "gpt-5.4", "effort": "high" },
      "codex_med": { "provider": "codex", "model": "gpt-5.4", "effort": "medium" },
      "neon_high": { "provider": "antigravity", "model": "gemini-4-neon", "effort": "high" },
      "hydrogen_med": { "provider": "antigravity", "model": "gemini-4-hydrogen", "effort": "medium" },
      "agy_fast": { "provider": "antigravity", "tier": "fast", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "opus_xhigh", "fallback": "neon_high" },
      "designer": { "use": "opus_xhigh", "fallback": "neon_high" },
      "artist": { "use": "opus_xhigh", "fallback": "neon_high" },
      "reviewer": { "use": "codex_high", "fallback": "opus_xhigh" },
      "implementer": { "use": "codex_med", "fallback": "hydrogen_med" },
      "runner": { "use": "codex_med", "fallback": "hydrogen_med" },
      "migrator": { "use": "codex_high", "fallback": "neon_high" },
      "navigator": { "use": "agy_fast", "fallback": "hydrogen_med" },
      "researcher": { "use": "agy_fast", "fallback": "hydrogen_med" },
      "triager": { "use": "hydrogen_med", "fallback": "codex_med" },
      "publisher": { "use": "hydrogen_med", "fallback": "codex_med" }
    }
  }
}
```

#### 6. OpenCode / BYOK

Routes roles using OpenCode `provider/model` identifiers (including OpenRouter or local Ollama models):

```json
{
  "models": {
    "enabled": true,
    "aliases": {
      "byok_deep": { "provider": "opencode", "model": "anthropic/claude-opus-4-6", "effort": "high" },
      "byok_code": { "provider": "opencode", "model": "openai/gpt-5.4", "effort": "medium" },
      "byok_fast": { "provider": "opencode", "model": "openrouter/google/gemini-2.5-flash", "effort": "low" },
      "local_fallback": { "provider": "opencode", "model": "ollama/qwen3-coder:30b", "effort": "low" }
    },
    "roles": {
      "architect": { "use": "byok_deep", "fallback": "byok_code" },
      "designer": { "use": "byok_deep", "fallback": "byok_code" },
      "artist": { "use": "byok_deep", "fallback": "byok_code" },
      "reviewer": { "use": "byok_code", "fallback": "byok_deep" },
      "implementer": { "use": "byok_code", "fallback": "local_fallback" },
      "runner": { "use": "byok_code", "fallback": "local_fallback" },
      "migrator": { "use": "byok_code", "fallback": "byok_deep" },
      "navigator": { "use": "byok_fast", "fallback": "local_fallback" },
      "researcher": { "use": "byok_fast", "fallback": "local_fallback" },
      "triager": { "use": "byok_fast", "fallback": "byok_code" },
      "publisher": { "use": "byok_fast", "fallback": "local_fallback" }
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
