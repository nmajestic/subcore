# RimWorld 1.7 Storytellers, Incidents & Pacing

Storytellers schedule colony events through `StorytellerDef` -> `StorytellerCompProperties` / `StorytellerComp` -> `IncidentDef` -> `IncidentWorker`, tracked against `StoryState` and colony threat points.

## Core Types & Defs to Inspect

- `subcore_def(action="schema", target="StorytellerDef")` — top-level storyteller definition, `comps` list, and population curves.
- `subcore_def(action="schema", target="IncidentDef")` — `category` (`IncidentCategoryDef`), `workerClass`, `baseChance`, `minRefireDays`, `earliestDay`, `pointsScaleable`.
- `subcore_src(action="subtypes", target="RimWorld.StorytellerComp")` — interval, threat-cycle, MTB, and on-off cadence components (`StorytellerCompProperties` + `StorytellerComp`).
- `subcore_src(action="subtypes", target="RimWorld.IncidentWorker")` — `CanFireNowSub(IncidentParms)` and `TryExecuteWorker(IncidentParms)` hooks.
- `subcore_src(action="type", target="RimWorld.StoryState")` — last-fired ticks and recent incident history used for cooldowns and `minRefireDays`.

## Pacing & Verification

- Never tune threat-point scaling or Mean Time Between (MTB) days by guesswork alone.
- Run multi-seed fast-sim scenarios using `subcore_scenario` with `storyteller_only_mode: true` or `fast_mode: true` to measure real incident frequency, threat-point curves, and `minRefireDays` behavior.
- Inspect live storyteller state and queued/recent incidents with `subcore_link_read(action="storyteller")`.

`portraitLarge` and `portraitTiny` need their own art. Use the `textures` skill to draw them; it has a style sheet for storyteller portraits.

For storyteller comp types, incident worker checks, and fast-sim verification steps, read [references/storyteller-comps.md](./references/storyteller-comps.md).
