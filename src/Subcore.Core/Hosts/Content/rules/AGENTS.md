# Subcore

Subcore RimWorld 1.7 modding tools.

## Routing

- Build, test, deploy, launch, or diagnose mod errors ("my mod is throwing errors"): use the `loop` skill (`subcore_dev`, `subcore_status`, `subcore_log`).
- Quick deploy + launch + error report: `/test` command.
- Inspect or update game, mods, projects paths, or test profiles: `subcore_config` or `subcore_status`.

## Rules

- Read `subcore_log` summary first; pass `entry_id` only for items needing a full stack trace.
- Poll long operations with `subcore_status(op_id, wait_seconds=15)` instead of tight polling loops.
