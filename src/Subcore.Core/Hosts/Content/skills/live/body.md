# Live RimWorld Inspection and Hot-Reload

Use Subcore Link to inspect and manipulate a running RimWorld instance without reading raw `Player.log` or guessing state.

## Inspect Live State First

1. **Query structured state before acting:** Call `subcore_link_read` with the narrowest view needed:
   - `overview`, `pawns`, `things`, `def`, `storyteller`, `messages`, `perf`, `patches`, `inspect`, `eval`, `trace`, `ui_tree`, or `capabilities`.
2. **Prefer state queries over screenshots:** Use `subcore_capture` only as an opt-in check for UI layout, rendering, or sprite issues, never as a substitute for `subcore_link_read`.

## Reproduce, Iterate, and Verify

1. **Reproduce before editing:** Use `subcore_link_act` (`spawn`, `incident`, `time`, `pawn`, `dev_action`, `save_reload`) to trigger the exact failure state in-game and confirm the bug.
2. **Hot-reload during iteration:**
   - Use `subcore_link_act` (`reload_xml` or `reload_csharp`) or `subcore deploy --watch` to apply edits to the running game.
   - If a change reports `"restart required"` (e.g., structural assembly or static initialization changes), stop and re-launch cleanly via `subcore_dev` rather than forcing a partial reload.
3. **Verify after reload:** Re-query `subcore_link_read` and `subcore_log()` summaries to confirm the fix and zero new errors.

## Escalating Complex Failures

- Delegate multi-symptom crashes, mod-conflict root-cause analysis, or deep log/stack-trace triage to the `triager` subagent instead of reading raw `Player.log`.
