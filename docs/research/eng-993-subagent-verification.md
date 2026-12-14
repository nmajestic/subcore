# ENG-993: Live Subagent Smoke Verification

**Date:** 2026-12-14
**Branch:** `t3/840db39a`
**Scope:** Verify `subcore` plugin loading, strict validation (`claude` and `agy`), specialist subagent registration (`triager`, `navigator`, `reviewer`, etc.), MCP tool exposure, and live headless Claude Code specialist-subagent execution on a temporary copy of `evals/repos/broken-csharp`.

---

## 1. Summary

- **Strict Plugin Validation (`claude` & `agy`):** Both `claude plugin validate --strict ~/.claude/skills/subcore` and `agy plugin validate --strict ~/.gemini/config/plugins/subcore` exited `0` (`Validation passed`). `agy plugin list --json` exited `0` and reported `subcore` (`0.8.0-dev`, enabled) with 24 skills, 7 agents, 1 rule (`AGENTS.md`), and 1 MCP server (`subcore`).
- **Claude Code Plugin & Agent Initialization (`stream-json` `system/init`):** Passing `--plugin-dir ~/.claude/skills/subcore` loaded `subcore@inline` (`0.8.0-dev`), connected the `plugin:subcore:subcore` MCP server (`status: "connected"`), exposed all 14 `mcp__plugin_subcore_subcore__*` tools, and registered all 7 `subcore:*` specialist subagents (`migrator`, `navigator`, `publisher`, `researcher`, `reviewer`, `runner`, `triager`).
- **Live Turn & Subagent Execution:** **Blocked (`exit 1`, HTTP 429 `usage_limit_reached`)** by the Anthropic account's 7-day usage limit (`"You've hit your weekly limit · resets 2pm (America/Los_Angeles)"`) before the model could take a turn (`duration_api_ms: 0`, `subagent_stats.spawned: 0`). Therefore, live specialist subagent delegation and compact report structure (`status`, `findings` <= 6 bullets, `refs`) remain unverified until quota resets.
- **Antigravity Live Execution:** `agy` plugin validation and listing pass strictly; live `agy` turn execution requires interactive OAuth login on this headless shell and was not run.

---

## 2. Plugin Validation & Listing Outputs

### 2.1 `claude plugin validate --strict ~/.claude/skills/subcore`

- **Exit code:** `0`
- **Result:** `✔ Validation passed`
- **Declared capabilities observed:**
  - `mcpServers`: `subcore` (`stdio`, `/home/nmajestic/.t3/worktrees/subcore/t3-7ba0960a-891b5241cdd53869/src/Subcore.Mcp/bin/Release/net10.0/subcore-mcp`)
  - `skills` (24): `subcore:adopt`, `subcore:comps`, `subcore:defs`, `subcore:docs`, `subcore:harmony`, `subcore:jobs`, `subcore:live`, `subcore:localization`, `subcore:loop`, `subcore:migrate`, `subcore:new`, `subcore:patches`, `subcore:performance`, `subcore:publish`, `subcore:quests`, `subcore:rendering`, `subcore:saving`, `subcore:scenario`, `subcore:source`, `subcore:storyteller`, `subcore:test`, `subcore:tutorial`, `subcore:ui`, `subcore:world`
  - `agents` (7): `subcore:migrator`, `subcore:navigator`, `subcore:publisher`, `subcore:researcher`, `subcore:reviewer`, `subcore:runner`, `subcore:triager`
- **Non-blocking directory submission notes:** Reported `README_MISSING`, `LICENSE_MISSING`, and `ICON_MISSING` warning (applicable only under `--profile directory`).

### 2.2 `agy plugin validate --strict ~/.gemini/config/plugins/subcore`

- **Exit code:** `0`
- **Result:** `✔ Validation passed`
- **Summary line:** `skills 24 · agents 7 · rules 1 · hooks 0 · mcpServers 1 · sidecars 0`
- **Informational note:** `plugin.json: no logo: the plugin shows a generic icon.`

### 2.3 `agy plugin list --json`

- **Exit code:** `0`
- **Output summary:**
  - `name`: `"subcore"`, `enabled`: `true`, `version`: `"0.8.0-dev"`, `path`: `"/home/nmajestic/.gemini/config/plugins/subcore"`
  - `skills`: 24 (`adopt`, `comps`, `defs`, `docs`, `harmony`, `jobs`, `live`, `localization`, `loop`, `migrate`, `new`, `patches`, `performance`, `publish`, `quests`, `rendering`, `saving`, `scenario`, `source`, `storyteller`, `test`, `tutorial`, `ui`, `world`)
  - `agents`: 7 (`migrator`, `navigator`, `publisher`, `researcher`, `reviewer`, `runner`, `triager`)
  - `rules`: `["AGENTS.md"]`
  - `mcpServers`: `["subcore"]`

---

## 3. Live Claude Code Headless Probe (`evals/repos/broken-csharp`)

### 3.1 Invocation

Copied `evals/repos/broken-csharp` to `/tmp/subcore-subagent-probe/` and executed:

```bash
claude -p "Investigate why this RimWorld 1.7 mod fails to build and has a broken Harmony patch, using specialist read-only investigation in parallel if available, and give me a concise diagnosis." \
  --plugin-dir ~/.claude/skills/subcore \
  --output-format stream-json \
  --verbose \
  --dangerously-skip-permissions \
  --no-session-persistence
```

### 3.2 Observed `system/init` State (`claude_code_version: 2.1.347`, `model: claude-opus-5-5`)

- **Plugin loaded:** `subcore` (`version: "0.8.0-dev"`, `source: "subcore@inline"`, `path: "/home/nmajestic/.claude/skills/subcore"`).
  - `plugin_errors` included one expected precedence notice for `subcore@skills-dir`: `Not loaded — the name "subcore" is already taken by a session-only plugin (--plugin-dir / --plugin-url), which takes precedence.`
- **MCP server connection:** `plugin:subcore:subcore` (`source: "plugin"`) reported `status: "connected"`.
- **Exposed `subcore` MCP tools (14):**
  - `mcp__plugin_subcore_subcore__subcore_capture`
  - `mcp__plugin_subcore_subcore__subcore_config`
  - `mcp__plugin_subcore_subcore__subcore_def`
  - `mcp__plugin_subcore_subcore__subcore_dev`
  - `mcp__plugin_subcore_subcore__subcore_diff`
  - `mcp__plugin_subcore_subcore__subcore_harmony`
  - `mcp__plugin_subcore_subcore__subcore_link_act`
  - `mcp__plugin_subcore_subcore__subcore_link_read`
  - `mcp__plugin_subcore_subcore__subcore_log`
  - `mcp__plugin_subcore_subcore__subcore_project`
  - `mcp__plugin_subcore_subcore__subcore_scenario`
  - `mcp__plugin_subcore_subcore__subcore_src`
  - `mcp__plugin_subcore_subcore__subcore_status`
  - `mcp__plugin_subcore_subcore__subcore_verify`
- **Registered specialist agents (`agents`):** `subcore:migrator`, `subcore:navigator`, `subcore:publisher`, `subcore:researcher`, `subcore:reviewer`, `subcore:runner`, `subcore:triager`.
- **Loaded `subcore` skills (`skills`):** `subcore:adopt`, `subcore:docs`, `subcore:migrate`, `subcore:new`, `subcore:publish`, `subcore:scenario`, `subcore:test`, `subcore:tutorial` (plus `mcp__plugin_subcore_subcore__*` slash commands).

### 3.3 Observed Turn & Subagent Execution Result

- **Exit code:** `1`
- **`rate_limit_event`:** `status: "rejected"`, `rateLimitType: "seven_day"`, `utilization: 1`, `resetsAt: 1797372000`
- **`result` event:**
  - `is_error: true`, `terminal_reason: "api_error"`, `api_error_status: 429`, `api_error_type: "rate_limit_error"`, `api_error: "usage_limit_reached"`
  - `result`: `"You've hit your weekly limit · resets 2pm (America/Los_Angeles)"`
  - `num_turns: 1`, `duration_api_ms: 0`, `subagent_stats.spawned: 0`
- **What could not be verified live:**
  - Whether Claude Code invokes `Agent` / `Task` calls targeting `subcore:triager`, `subcore:navigator`, or `subcore:reviewer` on this prompt.
  - Whether those subagents invoke `mcp__plugin_subcore_subcore__*` tools.
  - Whether specialist subagents return compact structured reports (`status`, `findings` <= 6 bullets, `refs`) instead of dumping raw file contents.

---

## 4. Cleanup

Removed `/tmp/subcore-subagent-probe/` and the temporary stream-json capture file after inspection.
