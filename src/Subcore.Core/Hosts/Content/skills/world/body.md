# RimWorld 1.7 World, Factions, and Map Generation

World and map generation in RimWorld 1.7 are driven by ordered `WorldGenStepDef` / `WorldGenStep` and `GenStepDef` / `GenStep` pipelines, `FactionDef` / `FactionGenerator` for world populations, `WorldObjectDef` / `WorldObject` for planet entities, and `IncidentWorker` for world-level events.

## Core Types & Defs to Inspect

- **Map generation (`GenStep` / `GenStepDef`):** Inspect subclasses via `subcore_src(action="subtypes", target="Verse.GenStep")` and schema via `subcore_def(action="schema", target="GenStepDef")`. Check `order` and `SeedPart` so steps run in the expected sequence.
- **World generation (`WorldGenStep` / `WorldGenStepDef`):** Inspect subclasses via `subcore_src(action="subtypes", target="RimWorld.Planet.WorldGenStep")` and schema via `subcore_def(action="schema", target="WorldGenStepDef")`.
- **Factions (`FactionDef` / `FactionGenerator`):** Inspect `subcore_def(action="schema", target="FactionDef")` and `subcore_src(action="type", target="RimWorld.FactionGenerator")` for settlement placement, goodwill, and tech-level constraints.
- **World objects (`WorldObject` / `WorldObjectDef`):** Inspect `subcore_src(action="subtypes", target="RimWorld.Planet.WorldObject")` and `subcore_def(action="schema", target="WorldObjectDef")` for planet-map sites, caravans, and custom `WorldObjectComp`s.
- **World incidents (`IncidentWorker`):** Inspect `subcore_src(action="subtypes", target="RimWorld.IncidentWorker")` for site-spawning or faction-triggered incidents.

## Determinism & Error Verification

- Always use RimWorld's seeded `Rand.PushState(seed)` / `Rand.PopState()` (and `GenStep.SeedPart`) instead of `System.Random` so worldgen and mapgen remain deterministic across runs.
- Verify generation across multiple seeds using `subcore_scenario` and inspect `subcore_log()` to confirm zero mapgen, worldgen, or faction-placement errors.
