# ENG-1026: T3 Code MCP registration, provider isolation, worktrees, and gateway behavior

Linear: [ENG-1026](https://linear.app/nmajestic/issue/ENG-1026/research-t3-code-mcp-registration-provider-isolation-worktrees-and) · Milestone v1.3.0

Checked on 2026-12-15 on Arch Linux against real `t3 v0.1.16` (`/opt/t3code-bin/resources/app.asar`,
`~/.t3/bin/t3`, `/usr/bin/t3code`) plus live `~/.t3/userdata/` inspection (read-only; no secrets
exposed). This document is the implementation contract for `ENG-1027`, `ENG-1028`, `ENG-1029`,
`ENG-1030`, and `ENG-1031`.

All host detection and install-method checks remain strictly filesystem- and `PATH`-based; Subcore
never queries package managers (`pacman`, `dpkg`, `apt`, `rpm`, `winget`, etc.).

---

## Summary Contracts for `v1.3.0`

| Area | Verified Contract (`t3 v0.1.16`) |
|---|---|
| **Base dir & settings path** | `T3CODE_HOME` / `--base-dir`, defaulting to `~/.t3` (Linux) or `%USERPROFILE%\.t3` (Windows). Settings live at `<baseDir>/userdata/settings.json`. |
| **Canonical `stdio` MCP entry** | `mcpServers.subcore = { "enabled": true, "transport": { "type": "stdio", "command": "<abs-path>", "args": [...], "env": [] } }`. **No `cwd` field.** `env` is an array of `{ name, value, sensitive }`, not a map. |
| **Live-server persistence** | `ServerSettingsService` watches `settings.json` (100 ms debounce) and hot-reloads external atomic writes. Own writes acquire a 1-permit semaphore and re-read from disk before patching, so external atomic writes are **not** clobbered. |
| **Antigravity isolation** | T3 spawns `agy acp --gemini-dir <profileDir>` (`GEMINI_HOME=<profileDir>`) and symlinks only `config/skills`, `antigravity-cli/skills`, `AGENTS.md`, `GEMINI.md`, `config/skills.json`, and `config/mcp_config.json` — **omitting `config/plugins/`**. |
| **Cross-provider skills & agents** | Deliver a manifest-tracked portable Subcore bundle (`~/.agents/skills/subcore` or `hosts.t3_code.plugin_dir`) and sync namespaced `subcore-<name>` skills + managed `AGENTS.md` blocks into `~/.agents/skills/`, `~/.gemini/config/skills/` + `~/.gemini/AGENTS.md`, `~/.claude/skills/` + `~/.claude/agents/`, and `~/.codex/AGENTS.md`. |
| **Duplicate MCP deconfliction** | Never add `"subcore"` to `disabledAgentMcpServers` when `mcpServers.subcore` is active (Claude maps it to `deniedMcpServers`, blocking T3's own entry). Antigravity (`withoutProfileMcp`) and Codex (`--config` override) deduplicate by name; for Claude Code (`--strict-mcp-config` unset), omit `.mcp.json` when T3 Code manages `subcore` MCP and warn in `doctor` on manual `~/.claude.json` duplicates. |
| **MCP Gateway & `roots`** | `McpGateway` proxies only OAuth HTTP servers; `stdio` servers are passed unchanged to each provider session with thread `cwd` (`worktreePath ?? projectRoot`). T3 does **not** send `roots/list` to `stdio` servers (though underlying providers or other hosts may). |
| **Git worktree layout** | `<worktreesDir>/<basename(projectRoot)>/<branchPrefix>-<sha256_hex_16>[-<n>]` (default `<baseDir>/worktrees/`), containing a standard `.git` file pointing to `<common-git-dir>/worktrees/<name>` with bidirectional `<worktree-admin-dir>/gitdir` back-pointer. |
| **Repo `t3.json` schema** | Optional `$schema`, `iconPath`, `defaultThreadEnvMode` (`"local" \| "worktree"`), `worktreeSubmodules`, `ignoreRepositories`, `worktreeLayout`, `worktreeSparsePatternsPath`, `scripts[]`. Each `scripts[]` item has `{ name, command, icon?, runOnWorktreeCreate?, runOnSettle?, stopOnSettle?, async?, previewUrl?, autoOpenPreview? }` — **no `id` field**, and `runOnWorktreeCreate` is per-script, not top-level. |
| **Automated eval isolation** | Use isolated `--base-dir <tmp>` per mode (`with-subcore` vs `without-subcore`) with `t3 serve --base-dir <tmp> --port <1-65535> --no-browser` (`t3 v0.1.16` validates `--port` in `1..65535`, rejecting `--port 0`) + `t3 thread start --base-dir <tmp> [--provider <p> --model <m>] --wait --json` + `t3 thread show --base-dir <tmp> --json`. In `without-subcore`, disable `mcpServers.subcore` and set `disabledAgentMcpServers: ["subcore"]`. |

---

## 1. Binary Locations, Base Directory & Detection Signals

### Verified on Linux (`t3 v0.1.16`)
- **CLI shim (`t3`):**
  - `~/.local/bin/t3` → symlink to `~/.t3/bin/t3`.
  - `~/.t3/bin/t3` sets `T3CODE_CLI_PATH`, defaults `T3CODE_HOME="${T3CODE_HOME:-$HOME/.t3}"`, sets `ELECTRON_RUN_AS_NODE=1`, and executes `/opt/t3code-bin/t3code /opt/t3code-bin/resources/app.asar/apps/server/dist/bin.mjs "$@"`.
  - `t3 --version` → `t3 v0.1.16`.
- **Desktop binary (`t3code`):**
  - `/usr/bin/t3code` → wrapper running `exec env APPDIR=/opt/t3code-bin /opt/t3code-bin/AppRun "$@"`.
  - Install dir: `/opt/t3code-bin/` (Electron binary `/opt/t3code-bin/t3code`, bundle `/opt/t3code-bin/resources/app.asar`).
- **Desktop entries & licenses:**
  - `/usr/share/applications/t3code.desktop` (`Exec=t3code %U`)
  - `~/.local/share/applications/com.t3tools.T3Code.desktop` (`Exec=/opt/t3code-bin/t3code %U`)
  - `/usr/share/licenses/t3code-bin/LICENSE` (AUR signal, alongside `/opt/t3code-bin`).
- **AppImage:** `*t3code*.AppImage` in standard AppImage search dirs.

### Base Directory (`T3CODE_HOME` / `--base-dir`) & Windows Equivalents
Verified in `apps/desktop/dist-electron/main.cjs` (`resolveDesktopBaseDir` / `resolveDesktopStateDir`) and `apps/server/dist/binCli-BwwSEvGl.mjs`:
- **Base dir:** `T3CODE_HOME` env var (or CLI `--base-dir`) if non-empty; otherwise `~/.t3` (Linux) or `%USERPROFILE%\.t3` (Windows).
- **State dir & settings:** `<baseDir>/userdata/settings.json`.
- **Windows CLI shim:** `%USERPROFILE%\.t3\bin\t3.cmd` (or `%USERPROFILE%\.local\bin\t3.cmd`, `PATH`), plus NSIS desktop installs under `%LOCALAPPDATA%\Programs\T3 Code`, `%LOCALAPPDATA%\T3Code`, or `%ProgramFiles%\T3 Code`.

### Install Method Classification (No Package Manager Queries)
- **AppImage:** `*t3code*.AppImage` binary or `.desktop` `Exec=` pointing to `.AppImage`.
- **AUR:** `/usr/share/licenses/t3code*` or `/opt/t3code-bin` (or Arch `/usr/bin/t3code` with `/etc/arch-release`).
- **Official:** `~/.t3/bin/t3`, `~/.local/bin/t3`, Windows installer / `t3.cmd`, or standard `/usr/bin` on non-Arch Linux.
- **Tarball:** Extracted under `/opt`, `~/.local`, or `~/Applications` without AUR markers.

---

## 2. `settings.json` MCP Schema & Live-Server Persistence

Verified from `apps/server/dist/src-CAerc8Mi.mjs` and `apps/server/dist/WorkflowStore-BAl6dwS9.mjs`:

### Server Name Rules
- Must match `/^[a-z][a-z0-9_-]*$/`, max length `48`.
- Reserved names rejected: `"t3-code"`, `"t3-code-direct"`. (`"subcore"` is valid.)

### Canonical `mcpServers` Entry Schema
```json
{
  "mcpServers": {
    "subcore": {
      "enabled": true,
      "transport": {
        "type": "stdio",
        "command": "/abs/path/to/subcore-mcp",
        "args": [],
        "env": []
      }
    }
  }
}
```
Schema details:
- `enabled`: optional boolean, defaults to `true`.
- `transport`: discriminated union of:
  - `{ "type": "stdio", "command": "<non-empty>", "args": string[], "env": EnvVar[] }`
  - `{ "type": "http", "url": "<non-empty>", "headers": EnvVar[], "oauth"?: { ... } }`
- `EnvVar` item: `{ "name": string, "value": string, "sensitive": boolean, "valueRedacted"?: boolean, "storedAs"?: { "server": string, "variable": string } }`.
- **No `cwd` field** on `stdio` transport (stripped on decode). **No `sse` transport** in `settings.json`.
- Flat `{ "command", "args" }` snippets are normalized on read by `readMcpServerSnippet`, but Subcore always writes the canonical `{ "enabled": true, "transport": { "type": "stdio", ... } }` form.
- **Preservation rule:** `HostInstaller` and `HostUninstaller` must preserve every unrelated key (`providerInstances`, `mcpGatewayEnabled`, `disabledAgentMcpServers`, `projectSettingsOverrides`, other `mcpServers` entries including `sensitive`/`valueRedacted`/`storedAs` fields), create a `.bak.<timestamp>` backup, and write atomically via temp file + rename.

### Related Fields
- `mcpGatewayEnabled`: `boolean` (default `false`).
- `disabledAgentMcpServers`: `string[]` (default `[]`). External agent MCP server IDs disabled by the user.
- `projectSettingsOverrides[projectId].mcpServers[name]`: `{ "enabled": boolean, "transport"?: Transport }`. Allows per-project toggling or overriding of a global server.

### Live-Server Hot-Reload & External Installer Safety
Verified in `apps/server/dist/WorkflowStore-BAl6dwS9.mjs` (`ServerSettingsService`):
1. **Hot-reload:** `ServerSettingsService` watches `dirname(settingsPath)` (including symlink target changes) with a **100 ms debounce**, invalidating its cache, re-reading/decoding `settings.json`, materializing secrets, and emitting `settingsUpdated`. New threads pick up updated `mcpServers` without restarting T3 Code (already-running threads keep their existing session until restarted or a new thread is opened).
2. **No clobbering:** `updateAndPersistSettings` acquires a 1-permit semaphore and re-reads `settings.json` from disk before applying any patch and writing atomically.
3. **CLI/IPC hooks:** `t3` exposes no user-facing `t3 mcp` or `t3 settings` CLI subcommand (`acp-mcp-bridge` and `acp-mcp-call` are unlisted internal commands for ACP agent terminals; `t3_mcp_server_update` is an MCP tool for authenticated `/mcp` clients). Atomic `settings.json` writes with timestamped backups are the official external-installer path.

---

## 3. Provider Isolation, Skills/Subagents & Duplicate MCP Deconfliction

Verified from `apps/server/dist/server-CEv32-zf.mjs` and `apps/server/dist/runtimeLayer-BeCQm5lQ.mjs`:

### Per-Driver Discovery Matrix

| Driver | MCP Discovery | `SKILL.md` Discovery | Subagents & Rules |
|---|---|---|---|
| **`claudeAgent`** | Passes T3 `mcpServers` via `--mcp-config` **without** `--strict-mcp-config` and with default `settingSources: ["user", "project", "local"]`. Also loads `~/.claude.json`, `<repo>/.mcp.json`, and enabled Claude plugins. | `~/.claude/skills/<dir>/SKILL.md` (depth 1), `<cwd>/.claude/skills`, managed dirs, `--plugin-dir`, enabled plugins (`installed_plugins.json`). | `~/.claude/CLAUDE.md`, `<cwd>/CLAUDE.md`, `~/.claude/agents/*.md`, `<cwd>/.claude/agents/*.md`, enabled plugin `agents/*.md`. |
| **`antigravity`** | Isolated `agy acp --gemini-dir <profileDir>` (`GEMINI_HOME=<profileDir>`). `withoutProfileMcp` strips any T3 server whose name matches `<profileDir>/config/mcp_config.json` (symlinked from `~/.gemini/config/mcp_config.json`). Does **not** link `~/.gemini/config/plugins/`. | `<profileDir>/config/skills/<dir>/SKILL.md` (symlinked ← `~/.gemini/config/skills`), `<profileDir>/antigravity-cli/skills`, `<cwd>/.gemini/skills`, `<cwd>/.agents/skills`, `skills.json` manifests (`~/.gemini/config/skills.json`). | `<profileDir>/AGENTS.md` (symlinked ← `~/.gemini/AGENTS.md`), `<profileDir>/GEMINI.md`, `<cwd>/AGENTS.md`, `<cwd>/.agents/rules/*.md`. No native user-level `agents/*.md` symlink. |
| **`codex`** | Passes T3 `mcpServers` as runtime `--config` overrides (`mcp_servers.<name>`), which override matching keys in `~/.codex/config.toml`. | `~/.agents/skills/<dir>/SKILL.md`, `~/.codex/skills/`, `<cwd>/.agents/skills/`, `<cwd>/.codex/skills/`. | `~/.codex/AGENTS.md`, `<cwd>/AGENTS.md`. |

### Why `~/.gemini/config/plugins/subcore/` Is Invisible to T3-Hosted Antigravity
`prepareAntigravityProfile` → `linkAntigravityUserConfig` in `server-CEv32-zf.mjs` symlinks (Linux) / junctions+copies (Windows) **only** six paths from `~/.gemini/` into `<baseDir>/userdata/providers/antigravity/<sha256>/`:
1. `config/skills` ← `~/.gemini/config/skills`
2. `antigravity-cli/skills` ← `~/.gemini/antigravity-cli/skills`
3. `AGENTS.md` ← `~/.gemini/AGENTS.md`
4. `GEMINI.md` ← `~/.gemini/GEMINI.md`
5. `config/skills.json` ← `~/.gemini/config/skills.json`
6. `config/mcp_config.json` ← `~/.gemini/config/mcp_config.json`

Because `config/plugins/` is omitted and `agy acp` runs with `GEMINI_HOME=<profileDir>`, everything in `~/.gemini/config/plugins/subcore/` is completely invisible inside T3 Code Antigravity sessions.

### Cross-Provider Delivery Contract (`ENG-1028`)
When `HostKind.T3Code` is detected, `subcore install` maintains a manifest-tracked portable Subcore bundle (default `~/.agents/skills/subcore`, overridable via `hosts.t3_code.plugin_dir`) and syncs atomic copies (avoiding Windows symlink privilege failures):
1. **Portable / Codex:** `~/.agents/skills/subcore-<skill>/SKILL.md` (+ `references/`) for all 24 skills, plus a managed `<!-- subcore:begin --> ... <!-- subcore:end -->` block in `~/.codex/AGENTS.md` when Codex is present.
2. **T3 Antigravity:** `~/.gemini/config/skills/subcore-<skill>/SKILL.md` (+ `references/`) + managed block in `~/.gemini/AGENTS.md` (both automatically symlinked by T3 into every isolated Antigravity profile).
3. **T3 Claude:** `~/.claude/skills/subcore-<skill>/SKILL.md` (+ `references/`) + `~/.claude/agents/subcore-<agent>.md` for all 7 specialist subagents.
4. **Idempotency & clean removal:** Every synced target is recorded in the bundle's `manifest.json` with `SubcoreVersion.Current`, checked for drift in `subcore doctor`, and cleanly removed (stripping only managed blocks from shared `AGENTS.md` files) on `subcore uninstall`.

### Duplicate MCP Server Deconfliction Contract (`ENG-1027` & `ENG-1028`)
1. **NEVER add `"subcore"` to `disabledAgentMcpServers`** while `mcpServers.subcore` is registered in T3's `settings.json`: `ClaudeAdapterV2` maps `disabledAgentMcpServers` to `sdkSettings.deniedMcpServers: [{ serverName }]`, which blocks **all** `subcore` servers in `claudeAgent` — including T3's own entry! `subcore doctor` must flag `"subcore"` in `disabledAgentMcpServers` as a warning/failure.
2. **Antigravity & Codex:** Safe by design when `subcore` is registered identically as `"subcore"`:
   - Antigravity's standalone plugin (`~/.gemini/config/plugins/subcore/mcp_config.json`) is not loaded inside T3; `~/.gemini/config/mcp_config.json` is deduplicated by `withoutProfileMcp`.
   - Codex's `~/.codex/config.toml` `[mcp_servers.subcore]` is overridden in-place by T3's runtime `--config` override.
3. **Claude Code:** Because `claudeAgent` does not pass `--strict-mcp-config`, registering `subcore` in **both** T3 `settings.json` and `~/.claude/skills/subcore/.mcp.json` (or `~/.claude.json`) causes `claudeAgent` to load both `mcp__subcore__*` and `mcp__plugin_subcore_subcore__*`, doubling tool-schema token spend.
   - When both `T3Code` and `ClaudeCode` are detected during `subcore install`, T3 Code owns `mcpServers.subcore` in `settings.json` and `~/.claude/skills/subcore/` omits `.mcp.json` (still shipping plugin metadata, skills, rules, and agents).
   - `subcore doctor` checks `~/.claude.json`, `~/.claude/skills/subcore/.mcp.json`, and `disabledAgentMcpServers`, warning clearly whenever a manual duplicate or `disabledAgentMcpServers` poisoning is detected.

---

## 4. MCP Gateway `cwd`, MCP `roots`, Worktrees & `t3.json`

### MCP Gateway (`mcpGatewayEnabled`) & `roots/list`
- `McpGateway` (`apps/server/dist/runtimeLayer-BeCQm5lQ.mjs`) only proxies HTTP MCP servers with a credential destination and active OAuth token.
- `stdio` MCP servers (`subcore-mcp`) are passed through unchanged to each provider session, which spawns them with `cwd = thread.worktreePath ?? project.workspaceRoot` (per-provider-session lifecycle, independent of `mcpGatewayEnabled`).
- T3 Code does **not** send `roots/list` or `notifications/roots/list_changed` to `stdio` MCP servers (its stateless reverse-client handler returns unsupported). Underlying provider runtimes or other MCP clients may still advertise `ClientCapabilities.Roots`, so `subcore-mcp` should probe `roots/list` only when `ClientCapabilities.Roots != null` (with bounded timeout and fallback) and otherwise return an actionable error instructing the agent to pass `mod` explicitly when `cwd` is not a RimWorld mod repository.

### Linked Git Worktree Layout
- Default base: `<baseDir>/worktrees` (`~/.t3/worktrees`, overridable by `settings.worktreesDirectory`).
- Path format: `<worktreesDir>/<basename(projectRoot)>/<branchPrefix>-<sha256_hex_16>[-<n>]`.
- Contains a `.git` **file**: `gitdir: /abs/path/to/<repo>/.git/worktrees/<name>`, paired with a back-pointer `<common-git-dir>/worktrees/<name>/gitdir` pointing back to `<worktree>/.git` and `<common-git-dir>/worktrees/<name>/commondir` (`../..`).
- `ProjectsBoundary` validates linked worktrees by checking the bidirectional `gitdir` link and requiring the resolved parent repository root to canonicalize inside `projects_dir` and not be excluded by `ignore_projects`.

### Verified Repo-Root `t3.json` Schema
Verified in `apps/server/dist/src-CAerc8Mi.mjs`:
```json
{
  "$schema": "https://t3.codes/schema/t3.json",
  "defaultThreadEnvMode": "worktree",
  "scripts": [
    {
      "name": "Build & Check",
      "command": "subcore check",
      "icon": "build"
    },
    {
      "name": "Deploy & Launch",
      "command": "subcore deploy --launch",
      "icon": "play"
    },
    {
      "name": "Run Scenarios",
      "command": "subcore scenario run",
      "icon": "test"
    },
    {
      "name": "Hot Reload",
      "command": "subcore deploy --watch --hot-reload",
      "icon": "debug"
    }
  ]
}
```
Schema rules & gotchas:
- Top-level optional keys: `$schema`, `iconPath` (non-empty, ≤ 512), `defaultThreadEnvMode` (`"local" | "worktree"`), `worktreeSubmodules` (`"recursive" | "top-level" | "none"`), `ignoreRepositories` (`string[]`), `worktreeLayout` (`{ create, remove? }`), `worktreeSparsePatternsPath`, `scripts` (max 50).
- `scripts[]` item keys: `name` (required), `command` (required), `icon` (`"play" | "test" | "lint" | "configure" | "build" | "debug"`, default `"play"`), `runOnWorktreeCreate` (`boolean`), `runOnSettle` (`boolean`), `stopOnSettle` (`boolean`), `async` (`boolean`, default `true`), `previewUrl`, `autoOpenPreview`.
- **Gotchas:** `scripts[]` entries do **not** have an `id` field, and `runOnWorktreeCreate` is per-script, not top-level.

---

## 5. `t3 thread` CLI & Automated Eval Isolation (`Subcore.Evals`)

Verified CLI flags (`t3 --help`, `t3 serve --help`, `t3 thread <subcommand> --help`):
- **Isolated state:** `--base-dir <dir>` (or `T3CODE_HOME=<dir>`) on `t3 serve`, `t3 project add`, and all `t3 thread` subcommands (`list`, `start`, `send`, `show`, `configure`).
- **Headless server:** `t3 serve --base-dir <dir> --port <1-65535> --no-browser` writes `<dir>/userdata/server-runtime.json`, which `t3 thread ... --base-dir <dir>` auto-discovers (`t3 v0.1.16` validates `--port` in `1..65535`, so `--port 0` is rejected).
- **Starting a run:**
  ```bash
  t3 thread start --base-dir <dir> \
    [--provider <instanceId> --model <slug>] \
    [--option <id=value>...] \
    [--worktree <base-ref> [--branch <name>]] \
    --wait --json <project-path> <prompt>
  ```
  - `--provider` and `--model` must be passed together when specified.
  - `--wait` exit codes: `0` = completed, `1` = failed, `2` = waiting for user input.
  - `--wait --json` emits `{ "threadId", "runId", "status", "reply", "error", "output"? }`.
- **Inspecting transcript:** `t3 thread show --base-dir <dir> --messages 100 --json <threadId>` returns `{ "thread", "messages": [{ "role", "runId", "text" }], "error" }`.
- **`with-subcore` vs `without-subcore` isolation:**
  - Never mutate the user's `~/.t3`. Create separate temp `--base-dir` roots per mode.
  - `with-subcore`: `<dir>/userdata/settings.json` enables `mcpServers.subcore` with canonical `stdio` transport.
  - `without-subcore`: `<dir>/userdata/settings.json` disables/omits `mcpServers.subcore` **and** sets `"disabledAgentMcpServers": ["subcore"]` so host-native agent configs (`~/.claude.json`, `~/.gemini/antigravity/mcp_config.json`, etc.) do not leak `subcore` into baseline runs.

---

## 6. Reproducible Read-Only Verification Commands

```bash
# 1. Inspect installed CLI & desktop entrypoints
which t3 t3code
readlink -f "$(which t3)"
t3 --version
cat ~/.t3/bin/t3
cat /usr/bin/t3code
ls -la ~/.local/share/applications/*T3Code* /usr/share/applications/t3code* /usr/share/licenses/t3code*

# 2. Verify t3 serve & t3 thread CLI flags
t3 --help
t3 serve --help
t3 thread --help
for sub in list start send show configure; do t3 thread "$sub" --help; done

# 3. Inspect settings.json keys (redacted; never prints secret values) and Antigravity profile symlinks
python3 -c '
import json, os
with open(os.path.expanduser("~/.t3/userdata/settings.json")) as f:
    d = json.load(f)
print("mcpGatewayEnabled:", d.get("mcpGatewayEnabled"))
print("mcpServers keys:", list(d.get("mcpServers", {}).keys()))
print("providerInstances:", {k: v.get("driver") for k, v in d.get("providerInstances", {}).items()})
print("subcore in disabledAgentMcpServers:", "subcore" in d.get("disabledAgentMcpServers", []))
'
ls -la ~/.t3/userdata/providers/antigravity/*/config/

# 4. Inspect stdio MCP schema, t3.json schema, linkAntigravityUserConfig, and McpGateway in app.asar
node -e '
const fs = require("fs");
const fd = fs.openSync("/opt/t3code-bin/resources/app.asar", "r");
const sizeBuf = Buffer.alloc(16);
fs.readSync(fd, sizeBuf, 0, 16, 0);
const jsonSize = sizeBuf.readUInt32LE(12);
const headerBuf = Buffer.alloc(jsonSize);
fs.readSync(fd, headerBuf, 0, jsonSize, 16);
const header = JSON.parse(headerBuf.toString("utf8"));
const dataOffset = 8 + sizeBuf.readUInt32LE(4);
function getFile(p) {
  let node = header;
  for (const part of p.split("/")) node = node.files[part];
  const buf = Buffer.alloc(node.size);
  fs.readSync(fd, buf, 0, node.size, dataOffset + Number(node.offset));
  return buf.toString("utf8");
}
const src = getFile("apps/server/dist/src-CAerc8Mi.mjs");
console.log("stdio schema:", src.slice(src.indexOf("K0=x({type:f(`stdio`)") - 60, src.indexOf("K0=x({type:f(`stdio`)") + 320));
console.log("t3.json schema:", src.slice(src.indexOf("const nR=`t3.json`"), src.indexOf("const nR=`t3.json`") + 500));
'
```
