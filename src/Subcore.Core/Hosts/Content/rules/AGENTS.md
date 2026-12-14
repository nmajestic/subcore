# Subcore

Subcore RimWorld 1.7 modding tools.

## Skills & Slash Commands

- Core loop & live: `loop` skill (`subcore_dev`, `subcore_status`, `subcore_log`), `live` skill (`subcore_link_read`, `subcore_link_act`).
- Code & defs: `source` skill (`subcore_src`), `defs` skill (`subcore_def`), `patches` skill (`subcore_verify`), `harmony` skill (`subcore_harmony`).
- Systems & quality: `comps`, `jobs`, `ui`, `rendering`, `storyteller`, `world`, `quests`, `localization`, `saving`, `performance`.
- Slash commands: `/test` (deploy & launch), `/scenario` (seeded tests), `/new` (scaffold), `/adopt` (standardize mod), `/docs` (Starlight docs), `/migrate` (build update), `/publish` (Workshop pre-flight), `/tutorial` (first mod).

## Specialist Subagents

Delegate heavy multi-file exploration, log triage, or parallel checks to subagents; run quick single lookups directly:

- `navigator`: trace vanilla C# mechanics, callers, overrides, and IL (`subcore_src`, `subcore_harmony`).
- `researcher`: find vanilla XML def templates, fields, and C# field usage (`subcore_def`, `subcore_src`).
- `reviewer`: audit Harmony patches, transpilers, and mod conflicts (`subcore_harmony`, `subcore_src`, `subcore_link_read`).
- `triager`: isolate root causes from failed tests, logs, and live state (`subcore_log`, `subcore_status`, `subcore_src`).
- `runner`: author and run seeded scenarios (`subcore_scenario`, `subcore_link_read`, `subcore_log`).
- `migrator`: assess RimWorld build-update breakages (`subcore_diff`, `subcore_verify`, `subcore_harmony`).
- `publisher`: run release lint, docs, and Workshop pre-flight checks (`subcore_verify`).

## Rules

- Read `subcore_log` summary first; pass `entry_id` only for items needing a full stack trace.
- Never read or grep whole decompiled RimWorld `.cs` files; use `subcore_src` (`type` outline first, then single-member `source`).
- Poll long operations with `subcore_status(op_id, wait_seconds=15)` instead of tight polling loops.
- Always run `subcore_def(action="check")` and `subcore_verify(action="patch_test")` before deploying XML edits.
- Run `subcore_harmony(action="patch_check")` and `subcore_harmony(action="conflicts")` after building C# patches and before deploying.
