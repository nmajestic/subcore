# Subcore

Subcore RimWorld 1.7 modding tools.

## Routing

- Build, test, deploy, launch, or diagnose mod errors ("my mod is throwing errors"): use the `loop` skill (`subcore_dev`, `subcore_status`, `subcore_log`).
- Explore RimWorld C# code ("how does RimWorld decide X", callers, field reads, overrides, subtypes, method source): use the `source` skill (`subcore_src`).
- Create, inspect, explain, or validate XML defs: use the `defs` skill (`subcore_def`). Modify existing defs with XPath patches: use the `patches` skill (`subcore_verify`).
- Write, check, conflict-scan, or inspect IL for Harmony 3.0 patches: use the `harmony` skill (`subcore_harmony`).
- Quick deploy + launch + error report: `/test` command.
- Inspect or update game, mods, projects paths, or test profiles: `subcore_config` or `subcore_status`.

## Rules

- Read `subcore_log` summary first; pass `entry_id` only for items needing a full stack trace.
- Never read or grep whole decompiled RimWorld `.cs` files; use `subcore_src` (`type` outline first, then single-member `source`).
- Poll long operations with `subcore_status(op_id, wait_seconds=15)` instead of tight polling loops.
- Always run `subcore_def(action="check")` and `subcore_verify(action="patch_test")` before deploying XML edits.
- Run `subcore_harmony(action="patch_check")` and `subcore_harmony(action="conflicts")` after building C# patches and before deploying.
