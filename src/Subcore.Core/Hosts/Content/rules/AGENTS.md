# Subcore

Subcore RimWorld 1.7 modding tools.

## Skills & Slash Commands

- Core & live: `loop` (`subcore_dev`, `subcore_status`, `subcore_log`), `live` (`subcore_link_read`, `subcore_link_act`).
- Code & defs: `source` skill (`subcore_src`), `defs` skill (`subcore_def`), `patches` skill (`subcore_verify`), `harmony` skill (`subcore_harmony`).
- Systems: `comps`, `jobs`, `ui`, `rendering`, `textures`, `storyteller`, `world`, `quests`, `localization`, `saving`, `performance`.
- Commands: `/test`, `/scenario`, `/new`, `/adopt`, `/docs`, `/migrate`, `/publish`, `/tutorial`.

## Specialist Subagents

Delegate multi-file exploration, implementation, art/UI, or triage:

- `architect`: strictly read-only architect; design/breakdown only, never writes production code.
- `implementer`: scoped C#, Harmony 3.0, and XML implementation.
- `designer`: IMGUI, Starlight docs, web pages, and Workshop presentation.
- `artist`: 2D `Textures/` sprites, directional sheets, `_m.png` masks, `Preview.png`.
- `navigator`: read-only vanilla C# mechanics, callers, overrides, IL.
- `researcher`: read-only vanilla XML def templates and C# field usage.
- `reviewer`: read-only C#, XML, Harmony 3.0, and mod conflict audit.
- `triager`: read-only root-cause triage from tests, logs, and live state.
- `runner`: deterministic seeded scenarios (`subcore_scenario`, `subcore_link_read`).
- `migrator`: RimWorld update impact analysis and scoped migration (`subcore_diff`).
- `publisher`: read-only release lint, docs, and Workshop pre-flight (`subcore_verify`).

## Rules

- Read `subcore_log` summary first; pass `entry_id` only for full stack traces.
- Never grep/read whole decompiled `.cs` files; use `subcore_src` (`type` outline, then member `source`).
- Poll long ops with `subcore_status(op_id, wait_seconds=15)`.
- Run `subcore_def(action="check")` and `subcore_verify(action="patch_test")` before deploying XML edits.
- Run `subcore_harmony(action="patch_check")` and `subcore_harmony(action="conflicts")` before deploying C# patches.
