# Subcore GUI Host Evaluation Runbook

This runbook provides a standardized manual evaluation procedure for GUI hosts that do not expose a headless CLI runner or raw token telemetry:

- **Claude Desktop (Code tab)**
- **Antigravity App**
- **T3 Code (Desktop / Web UI)**

> **Note:** For automated headless runs against T3 Code, use `dotnet run --project evals/Subcore.Evals -- --host t3-code --mode compare`. Use the **T3 Code** procedure below when recording interactive GUI telemetry or testing provider/worktree behavior manually.

---

## 1. Prepare a Clean Workspace Copy

Never run evaluations directly against `evals/repos/` or your main repository checkout. Create an isolated temporary copy for each `(task, mode)` run:

```bash
TASK_ID="<task-id>"
MODE="with-subcore"   # or without-subcore
WORKDIR="/tmp/subcore-gui-eval/${TASK_ID}-${MODE}"

rm -rf "$WORKDIR"
mkdir -p "$(dirname "$WORKDIR")"
cp -a "<starting_repo_path>" "$WORKDIR"
```

Open `$WORKDIR` as the project/workspace folder in the target GUI host.

---

## 2. Configure Session Mode

Run each task twice in separate fresh conversations:

### A. `with-subcore`
- **Claude Desktop (Code tab):** Ensure the Subcore MCP server and Subcore plugin/skills are enabled in settings. Start a **new** conversation in `$WORKDIR`.
- **Antigravity App:** Ensure the Subcore MCP server and Subcore skills/plugins are enabled in workspace/global settings. Start a **new** conversation in `$WORKDIR`.
- **T3 Code:** Ensure `mcpServers.subcore` is enabled (`"enabled": true` with `stdio` transport to `subcore-mcp`) and `"subcore"` is **not** listed in `disabledAgentMcpServers`. Start a **new** thread in `$WORKDIR` (or a fresh worktree thread).

### B. `without-subcore`
- **Claude Desktop (Code tab):** Temporarily disable the Subcore MCP server and Subcore plugin/skills in settings (or use a clean profile without Subcore). Start a **new** conversation in a fresh `$WORKDIR` copy.
- **Antigravity App:** Temporarily disable the Subcore MCP server and Subcore skills/plugins in settings. Start a **new** conversation in a fresh `$WORKDIR` copy.
- **T3 Code:** Set `mcpServers.subcore.enabled` to `false` **and** add `"subcore"` to `disabledAgentMcpServers` (`["subcore"]`) so `AgentMcpServers` does not load host-level Subcore configs from `~/.claude` or `~/.gemini`. Start a **new** thread in a fresh `$WORKDIR` copy.

---

## 3. Execute the Task & Measure Telemetry

1. Copy the exact `prompt` from `evals/tasks.json` for `<task-id>`.
2. Start a timer when submitting the prompt and stop it when the agent finishes its final response (**wall time in seconds**).
3. Do not intervene unless the GUI prompts for a standard tool-execution approval (record whether approval was required, and avoid giving hints).

### Token & Activity Measurement Rules

When a GUI host exposes exact token counts in its session inspector/usage drawer, record them and mark `token_source = exact`.

When a GUI host **does not** expose raw token counters, record all of the following and mark `token_source = estimated`:

| Measurement | How to Record |
| --- | --- |
| **Turn count** | Exact number of user + assistant turns in the conversation |
| **Tool-call count** | Exact count of tool invocations shown in the UI (and per-tool breakdown if visible) |
| **Wall time (s)** | Stopwatch seconds from prompt submission to final response completion |
| **Estimated tokens** | `ceil((len(prompt) + len(assistant_responses) + len(visible_tool_outputs)) / 4)` using character counts |
| **Observed skill triggers** | Exact skill names loaded/invoked (e.g., `Skill` tool calls or `SKILL.md` reads) |
| **Observed subagent triggers** | Exact subagent types/roles invoked (`Agent`, `invoke_subagent`, etc.) |

---

## 4. Verify Pass / Fail

Run the automated verifier against the modified temp workspace copy:

```bash
dotnet run --project evals/Subcore.Evals -- verify --task "$TASK_ID" --workdir "$WORKDIR"
```

(Add `--subcore /path/to/subcore` if testing a specific binary.)

Record `"pass": true/false` and the individual `checks` from the verifier output.

---

## 5. Results Recording Template

Record each run in your evaluation log using the table below, explicitly noting `exact` vs `estimated` in the **Token Source** column:

| Host | Task ID | Mode | Pass | Wall (s) | Turns | Tool Calls | Tokens | Token Source | Observed Skills | Observed Subagents | Notes |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Claude Desktop (Code) | example-task | with-subcore | PASS | 42.0 | 3 | 8 | 4120 | estimated | rimworld-mod | research | |
| Claude Desktop (Code) | example-task | without-subcore | FAIL | 75.5 | 5 | 14 | 8950 | estimated | - | - | |
| Antigravity App | example-task | with-subcore | PASS | 38.2 | 3 | 7 | 3890 | exact | rimworld-mod | research | |
| T3 Code (claudeAgent) | example-task | with-subcore | PASS | 36.4 | 3 | 7 | 4050 | exact | rimworld-mod | research | worktree=off |

---

## 6. T3 Code Interactive Telemetry Guide

Use this checklist when running manual GUI evaluations inside **T3 Code** so results remain comparable across providers and isolated from `~/.t3`:

1. **Isolated Profile (`--base-dir` / `T3CODE_HOME`):**
   - Launch an isolated instance (`t3 serve --base-dir /tmp/t3-gui-eval --port <1-65535> --no-browser` or `t3 serve --base-dir /tmp/t3-gui-eval --no-browser`, or set `T3CODE_HOME=/tmp/t3-gui-eval`) instead of mutating your personal `~/.t3/userdata/settings.json`.
   - Verify `<baseDir>/userdata/settings.json` has the intended `mcpServers.subcore` and `disabledAgentMcpServers` state before starting each mode.
2. **Provider Switching (`antigravity`, `claudeAgent`, `codex`):**
   - Select the target provider and model in the T3 Code thread composer before submitting the prompt (e.g., `antigravity`, `claudeAgent`, or `codex`).
   - Record the exact provider + model in the **Host** or **Notes** column (e.g., `T3 Code (claudeAgent / claude-sonnet-4-6)`).
3. **Worktree Threads vs. Direct Workspace:**
   - Either open `$WORKDIR` directly as a local project thread, or enable T3 Code's **Worktree** toggle on a clean git repo copy so each `(task, mode)` run starts from an unmodified tree.
   - If using a worktree thread, pass the worktree path (not the base repo) to `evals/Subcore.Evals -- verify`.
4. **Recording Telemetry:**
   - **Wall time (s):** Measure from prompt submission until the thread run status returns to idle.
   - **Token usage:** Record exact input/output/cache tokens from the T3 Code context/usage inspector if shown (`exact`), or fall back to the character-count formula (`estimated`).
   - **Skill & subagent triggers:** Inspect the thread tool-call timeline for `Skill`, `SKILL.md` reads, `Agent`, `invoke_subagent`, or `delegate_task` calls.
