# ENG-943: Linux host registration, native plugins, skills, and detection

Linear: [ENG-943](https://linear.app/nmajestic/issue/ENG-943/check-how-each-host-registers-mcp-servers-skills-and-commands-on-linux) · Milestone v0.4.0

Checked on 2026-12-14 on Arch Linux against `claude 2.1.346` and `agy 1.5.30` plus official host
documentation. This document is the implementation reference for `subcore install`,
`subcore uninstall`, and `subcore doctor`.

`~` below is the user's home folder. `$XDG_CONFIG_HOME` defaults to `~/.config` when unset.
All detection and install-method checks are strictly filesystem- and `PATH`-based; Subcore never
queries package managers (`pacman`, `dpkg`, `apt`, `rpm`, etc.).

## Answer

| Host & surface | Native install / registration path | MCP registration file & schema | Skills & `/<name>` slash commands | Always-on routing hint mechanism | Detection signals (no package manager) |
|---|---|---|---|---|---|
| **Claude Code** | `~/.claude/skills/subcore/` (auto-loads as `subcore@skills-dir`) | `.mcp.json` inside plugin root (`{ "mcpServers": { "subcore": { "command": "<abs-path>", "args": [...] } } }`) | `skills/loop/SKILL.md` (`user-invocable: false`); `skills/test/SKILL.md` (registers `/subcore:test`) | MCP server `instructions` field on `initialize` + trigger-style skill descriptions (`CLAUDE.md` at plugin root is **not** loaded) | `hosts.claude_code` override, `claude` on `PATH`, `~/.local/bin/claude`, `/usr/local/bin/claude`, `/usr/bin/claude`, `~/.local/share/claude/versions/*`, `~/.claude`, `~/.claude.json`, `claude-code*.desktop` |
| **Claude Desktop (Code tab)** | Reuses `~/.claude/skills/subcore/` | Reuses `.mcp.json` inside `~/.claude/skills/subcore/` | Reuses `skills/loop/SKILL.md` and `skills/test/SKILL.md` (`/subcore:test`), plus subagents | Reuses MCP server `instructions` + trigger-style skill descriptions | Same as Claude Desktop below |
| **Claude Desktop (Chat tab)** | `$XDG_CONFIG_HOME/Claude/claude_desktop_config.json` (default `~/.config/Claude/claude_desktop_config.json`) | `mcpServers.subcore` entry in `claude_desktop_config.json` (`{ "command": "<abs-path>", "args": [...] }`) | MCP Prompts (`prompts/list`, `prompts/get` — specifically `test`) | MCP server `instructions` field on `initialize` | `hosts.claude_desktop` override, `claude-desktop*` on `PATH`, `claude-desktop*.desktop` / `claude.desktop`, `/opt/claude-desktop`, `/opt/Claude`, `/usr/lib/claude-desktop`, `~/.local/share/claude-desktop`, `~/.local/opt/claude-desktop`, `*claude*.AppImage`, `$XDG_CONFIG_HOME/Claude` |
| **Antigravity App** | `~/.gemini/config/plugins/subcore/` (shared with Antigravity CLI) | `mcp_config.json` inside plugin root (`{ "mcpServers": { "subcore": { "command": "<abs-path>", "args": [...] } } }`) | `skills/loop/SKILL.md` (`disable-slash-command: true`); `skills/test/SKILL.md` (registers `/test`) | `rules/AGENTS.md` inside plugin root (auto-loaded whenever plugin is enabled) + MCP `instructions` | `hosts.antigravity_app` override, `antigravity` on `PATH`, `*antigravity*.desktop`, app dirs with `antigravity` binary, `*antigravity*.AppImage`, `~/.config/Antigravity` (with `User`/`Preferences`/`Local State`), `~/.gemini/antigravity` |
| **Antigravity CLI** | `~/.gemini/config/plugins/subcore/` (shared with Antigravity App) | `mcp_config.json` inside plugin root (`{ "mcpServers": { "subcore": { "command": "<abs-path>", "args": [...] } } }`) | `skills/loop/SKILL.md` (`disable-slash-command: true`); `skills/test/SKILL.md` (registers `/test`) | `rules/AGENTS.md` inside plugin root (auto-loaded whenever plugin is enabled) + MCP `instructions` | `hosts.antigravity_cli` override, `agy` on `PATH`, `~/.local/bin/agy`, `/usr/local/bin/agy`, `/usr/bin/agy`, `~/.gemini/antigravity-cli` |

## Host-by-Host Specifications

### Claude Code

Claude Code discovers local plugins placed under `~/.claude/skills/<name>/` automatically on the
next session or via `/reload-plugins` (registered as `subcore@skills-dir`). Verified on
`claude 2.1.346` using `claude plugin init`, `claude plugin list`, and
`claude plugin validate --strict`. This requires no marketplace entry and never edits
`~/.claude/settings.json`.

#### Plugin Layout & Manifest (`~/.claude/skills/subcore/`)

| File / Path | Purpose & Schema | Notes |
|---|---|---|
| `.claude-plugin/plugin.json` | Plugin manifest | `$schema`: `"https://anthropic.com/claude-code/plugin.schema.json"`, `name`: `"subcore"`, `version`, `description`, `author` |
| `.mcp.json` | Plugin-scoped MCP server registration | `{ "mcpServers": { "subcore": { "command": "<abs-path>", "args": [...] } } }` |
| `skills/loop/SKILL.md` | Agent-triggered dev loop skill | Frontmatter `user-invocable: false` so it stays hidden from `/` menu |
| `skills/loop/references/dev-loop.md` | Supporting reference loaded by `loop` skill | Referenced from `skills/loop/SKILL.md` |
| `skills/test/SKILL.md` | User-invoked & agent-triggered test skill | Registers namespaced `/subcore:test` (avoids built-in command collisions) |

```json
{
  "$schema": "https://anthropic.com/claude-code/plugin.schema.json",
  "name": "subcore",
  "version": "0.4.0",
  "description": "RimWorld modding toolkit: build, validate, inspect, and launch.",
  "author": {
    "name": "Subcore"
  }
}
```

> **Critical empirical finding (`CLAUDE.md`):** `CLAUDE.md` at the plugin root is **not** loaded as
> project context by Claude Code and causes a strict validation warning in
> `claude plugin validate --strict`:
>
> `CLAUDE.md at the plugin root is not loaded as project context. To ship context with your plugin, use a skill (skills/<name>/SKILL.md) instead.`
>
> Always-on routing hints reach Claude Code via the MCP server's `instructions` field (delivered
> during MCP `initialize`) combined with trigger-style `description` fields in `SKILL.md`.

#### Detection & Install Method (Claude Code)

Detection must work even on a fresh install before the user's first launch:

| Check | Targets |
|---|---|
| Config override | `hosts.claude_code` in `~/.config/subcore/config.json` |
| Binaries & `PATH` | `claude` on `PATH`, `~/.local/bin/claude`, `/usr/local/bin/claude`, `/usr/bin/claude`, `~/.local/share/claude/versions/*` |
| State & config dirs | `~/.claude`, `~/.claude.json` |
| Desktop entries | `claude-code*.desktop` under `/usr/share/applications`, `/usr/local/share/applications`, `~/.local/share/applications` |

Install-method heuristic (filesystem-only, evaluated on the resolved binary path):

| Resolved binary / filesystem evidence | Install method |
|---|---|
| Under `~/.local/share/claude`, `~/.local/bin`, `node_modules`, `.npm`, `pnpm`, `nvm`, or `/usr/bin` | `official` |
| Under `/opt/` with `/usr/share/licenses/claude-code*` present | `AUR` |
| Under `/opt/` without `/usr/share/licenses/claude-code*` | `tarball` |
| None of the above | `unknown` |

---

### Claude Desktop

Claude Desktop exposes two supported modding surfaces and one unsupported VM mode on Linux
(official `.deb`/apt, AUR `claude-desktop`, and AppImage):

| Surface | Support status | Registration & behavior |
|---|---|---|
| **Code tab** | **Primary supported modding mode** | Reuses Claude Code's native plugin at `~/.claude/skills/subcore/` (skills, `/subcore:test` command, subagents, MCP tools). |
| **Chat tab** | **Inspect/launch-only** (unless paired with a filesystem MCP server) | Reads `$XDG_CONFIG_HOME/Claude/claude_desktop_config.json` (default `~/.config/Claude/claude_desktop_config.json`). Subcore adds only `mcpServers.subcore` (`{ "command": "<abs-path>", "args": [...] }`). Always back up existing `claude_desktop_config.json` before modifying. Uses **MCP Prompts** (`prompts/list`, `prompts/get` — specifically `test`) for slash workflows and MCP server `instructions` for always-on routing. |
| **Cowork** | **Unsupported / out of scope** | Runs inside a local QEMU/KVM virtual machine boundary and cannot directly launch the host's RimWorld install, Steam library, or GPU. Explicitly out of scope for host RimWorld launches. |

#### Detection & Install Method (Claude Desktop)

Detection must work even on a fresh install before the user's first launch:

| Check | Targets |
|---|---|
| Config override | `hosts.claude_desktop` in `~/.config/subcore/config.json` |
| Commands on `PATH` | `claude-desktop`, `claude-desktop-native`, `claude-desktop-app` |
| Desktop entries | `claude-desktop*.desktop`, `claude.desktop` in `/usr/share/applications`, `/usr/local/share/applications`, `~/.local/share/applications` |
| Install directories | `/opt/claude-desktop`, `/opt/Claude`, `/usr/lib/claude-desktop`, `~/.local/share/claude-desktop`, `~/.local/opt/claude-desktop` |
| AppImage | `*claude*.AppImage` in `~/Applications`, `~/.local/bin`, `/opt` |
| Config directory | `$XDG_CONFIG_HOME/Claude` (default `~/.config/Claude`) |

Install-method heuristic (filesystem-only):

| Filesystem evidence | Install method |
|---|---|
| Binary or package matches `*.AppImage` | `AppImage` |
| `/usr/share/doc/claude-desktop` exists, or `/usr/lib/claude-desktop` with `/etc/debian_version` | `official` |
| `/opt/claude-desktop` or `/usr/share/licenses/claude-desktop*`, or `/usr/lib/claude-desktop` with `/etc/arch-release` | `AUR` |
| Under `~/.local/`, `~/Applications`, or `/opt/` (non-Arch) | `tarball` |
| None of the above | `unknown` |

---

### Antigravity App & Antigravity CLI (`agy`)

Antigravity App (official Linux `.tar.gz` tarball and AUR) and Antigravity CLI (`agy`) share a
single native plugin directory: `~/.gemini/config/plugins/subcore/`. Registering the plugin there
enables it for both surfaces automatically.

Subcore must **never** hand-edit `~/.gemini/config/config.json`, **never** edit global
`~/.gemini/config/mcp_config.json`, and **never** write deprecated Antigravity workflows.

#### Plugin Layout & Manifest (`~/.gemini/config/plugins/subcore/`)

Validated with `agy plugin validate --strict` on `agy 1.5.30` (`✔ Validation passed`, 0 errors,
0 warnings):

| File / Path | Purpose & Schema | Notes |
|---|---|---|
| `plugin.json` | Plugin manifest | `$schema`: `"https://antigravity.google/schemas/v1/plugin.json"`, `name`: `"subcore"`, `displayName`: `"Subcore"`, `version`, `description`, `suggestedPrompts` |
| `mcp_config.json` | Plugin-scoped MCP server registration | `{ "mcpServers": { "subcore": { "command": "<abs-path>", "args": [...] } } }` |
| `skills/loop/SKILL.md` | Agent-triggered dev loop skill | Frontmatter `disable-slash-command: true` hides it from `/` menu while remaining agent-triggered |
| `skills/loop/references/dev-loop.md` | Supporting reference loaded by `loop` skill | Referenced from `skills/loop/SKILL.md` |
| `skills/test/SKILL.md` | User-invoked & agent-triggered test skill | Registers `/test` directly (confirmed no built-in `/test` collision in Antigravity CLI/App) |
| `agents/` | Specialist subagents directory | Reserved for specialist subagents in v0.10.0 |
| `rules/AGENTS.md` | Always-on plugin rule | Loaded automatically by Antigravity whenever the plugin is enabled |

```json
{
  "$schema": "https://antigravity.google/schemas/v1/plugin.json",
  "name": "subcore",
  "displayName": "Subcore",
  "version": "0.4.0",
  "description": "RimWorld modding toolkit: build, validate, inspect, and launch.",
  "suggestedPrompts": []
}
```

#### Detection & Install Method (Antigravity App)

> **Important empirical false-positive note:** On Arch Linux with only `agy` CLI installed,
> `~/.config/antigravity/credential-user-scope` and `~/.gemini/config/` exist even when
> Antigravity App is **not** installed. Antigravity App detection **must not** rely on
> `~/.gemini/config` or `~/.config/antigravity/credential-user-scope` alone.

| Check | Targets |
|---|---|
| Config override | `hosts.antigravity_app` in `~/.config/subcore/config.json` |
| Command on `PATH` | `antigravity` |
| Desktop entries | `*antigravity*.desktop` in `/usr/share/applications`, `/usr/local/share/applications`, `~/.local/share/applications` |
| App directories (must contain `antigravity` binary) | `/opt/antigravity`, `/opt/Antigravity`, `/opt/antigravity-ide`, `/opt/google-antigravity`, `~/.local/opt/antigravity`, `~/.local/share/antigravity`, `~/.local/share/Antigravity`, `~/Applications/Antigravity*` |
| AppImage | `*antigravity*.AppImage` |
| App profile / state dirs | `~/.config/Antigravity` containing `User`, `Preferences`, or `Local State`; or `~/.gemini/antigravity` |

Install-method heuristic (filesystem-only):

| Filesystem evidence | Install method |
|---|---|
| Matches `*.AppImage` | `AppImage` |
| `/usr/share/licenses/antigravity*` or `/usr/share/licenses/google-antigravity*`, or (`/usr/bin/antigravity` + `/opt/antigravity*` + `/usr/share/applications/antigravity*.desktop` on Arch) | `AUR` |
| Under `/opt/`, `~/.local/`, or `~/Applications/` | `tarball` |
| `/usr/bin/antigravity` on non-Arch | `official` |
| None of the above | `unknown` |

#### Detection & Install Method (Antigravity CLI)

| Check | Targets |
|---|---|
| Config override | `hosts.antigravity_cli` in `~/.config/subcore/config.json` |
| Binaries & `PATH` | `agy` on `PATH`, `~/.local/bin/agy`, `/usr/local/bin/agy`, `/usr/bin/agy` |
| State directory | `~/.gemini/antigravity-cli` |

Install-method heuristic (filesystem-only):

| Resolved binary / filesystem evidence | Install method |
|---|---|
| `~/.local/bin/agy` | `official` |
| `/usr/share/licenses/antigravity-cli*` or `/usr/share/licenses/agy*` | `AUR` |
| Under `/opt/` or `~/.local/opt/` | `tarball` |
| `/usr/bin/agy` | `AUR` on Arch (`/etc/arch-release`), `official` otherwise |
| None of the above | `unknown` |

---

## Unified `SKILL.md` Slash Commands & Namespacing

Subcore ships the same two core skills (`loop` and `test`) across native plugin hosts, using
host-appropriate frontmatter to control slash-menu visibility and avoid built-in collisions:

| Skill / Workflow | Antigravity App & CLI | Claude Code & Claude Desktop (Code tab) | Claude Desktop (Chat tab) | Built-in collision check |
|---|---|---|---|---|
| `loop` | `skills/loop/SKILL.md` with `disable-slash-command: true` (hidden from `/`, agent-triggered) | `skills/loop/SKILL.md` with `user-invocable: false` (hidden from `/`, agent-triggered) | Not applicable (Chat tab has no local workspace loop; `instructions` routes to tools) | Hidden from `/` menu on all plugin hosts |
| `test` | `skills/test/SKILL.md` → registers `/test` | `skills/test/SKILL.md` → registers `/subcore:test` | MCP Prompt `test` (`prompts/list`, `prompts/get`) + MCP server `instructions` | Confirmed unused: `/test` has no built-in collision in Antigravity CLI/App; `/subcore:test` is plugin-namespaced in Claude Code |

## Config Overrides & Absolute MCP Command Resolution

Users can override host detection and the registered MCP executable in
`~/.config/subcore/config.json`:

- `hosts`: per-host path or enable/disable overrides (`hosts.claude_code`, `hosts.claude_desktop`,
  `hosts.antigravity_app`, `hosts.antigravity_cli`).
- `mcp_command`: explicit executable path (and optional arguments) to write into host MCP configs
  instead of auto-resolving the running `subcore` binary.

**Why absolute paths are required:** GUI desktop hosts (Claude Desktop, Antigravity App) launched
from a desktop entry or application menu inherit a minimal environment `PATH` that frequently
omits `~/.local/bin` and user-managed toolchain directories. Writing a bare `"subcore"` command
into `mcp_config.json`, `.mcp.json`, or `claude_desktop_config.json` fails to spawn the server when
launched from a GUI session. `subcore install` must always resolve and write an absolute path
`<abs-path>` for `"command"`.

## How to Reproduce (Read-Only Commands)

```bash
# Claude Code 2.1.346 — inspect scaffold, validate strict rules, and list loaded plugins
claude plugin init --help
claude plugin validate --strict ~/.claude/skills/subcore
claude plugin list

# Antigravity CLI 1.5.30 — validate strict rules and list plugins as JSON
agy plugin validate --strict ~/.gemini/config/plugins/subcore
agy plugin list --json
```
