# RimWorld Mod Dev Loop

Use Subcore's MCP tools for the build -> deploy -> launch -> log loop instead of shelling out to `dotnet` or starting RimWorld manually.

## Standard Loop

1. **Deploy and launch:** Call `subcore_dev(action="deploy", launch=true)` (pass `mod` if not in the mod folder; pass `no_map=true` when you only need menu/XML load checks).
2. **Wait without tight polling:** `launch`, `deploy(launch=true)`, and C# `deploy` start in the background and return an `op_id` right away. Call `subcore_status(op_id=..., wait_seconds=15)` until `done: true`.
3. **Read the log summary first:** Inspect the `log` summary returned by the completed op, or call `subcore_log()`. Do **not** pass `all=true` unless specifically asked.
4. **Drill into one entry at a time:** Call `subcore_log(entry_id=N)` only for the numbered tested-mod items whose full stack trace or variants you need to fix.
5. **Fix and repeat:** Edit the mod, run `subcore_dev(action="deploy", launch=true)` again (it keeps the old game open if the new build fails), and close the test game with `subcore_dev(action="stop")` when finished.

## When to Use Each Tool

| Tool | Use when |
| --- | --- |
| `subcore_dev` | `build`, `test`, `format`, `check`, `deploy` (optional `launch=true`), `launch`, `stop`, or `modlist`. |
| `subcore_status` | Check version, paths, active test game, or poll a background `op_id` with `wait_seconds` (up to 15). |
| `subcore_log` | Read filtered errors and warnings from the last test game; pass `entry_id` for one full stack trace. |
| `subcore_config` | Inspect or update `game_dir`, `mods_dir`, `projects_dir`, or named test `profiles`. |

For action options, failure recovery, named profiles, and stack trace line numbers, read [references/dev-loop.md](./references/dev-loop.md).
