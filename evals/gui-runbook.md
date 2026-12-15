# Subcore GUI Host Evaluation Runbook

This runbook provides a standardized manual evaluation procedure for GUI hosts that do not expose a headless CLI runner or raw token telemetry:

- **Claude Desktop (Code tab)**
- **Antigravity App**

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

### B. `without-subcore`
- **Claude Desktop (Code tab):** Temporarily disable the Subcore MCP server and Subcore plugin/skills in settings (or use a clean profile without Subcore). Start a **new** conversation in a fresh `$WORKDIR` copy.
- **Antigravity App:** Temporarily disable the Subcore MCP server and Subcore skills/plugins in settings. Start a **new** conversation in a fresh `$WORKDIR` copy.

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
