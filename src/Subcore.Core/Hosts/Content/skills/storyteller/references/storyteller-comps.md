# Storyteller Comps, Incidents & Pacing Checklist

## Architecture Flow

1. **`StorytellerDef`** defines a storyteller's `comps` (each entry is a `StorytellerCompProperties` subclass paired with a `StorytellerComp` `compClass`).
2. **`StorytellerComp.MakeIntervalIncidents(IIncidentTarget)`** runs on the storyteller interval, checks `StoryState` and threat points, and emits `FiringIncident`s.
3. **`IncidentDef`** binds an `IncidentCategoryDef` (e.g., `ThreatBig`, `Misc`, `FactionArrival`) and an `IncidentWorker` subclass.
4. **`IncidentWorker`** gates execution in `CanFireNowSub(IncidentParms parms)` and executes the event in `TryExecuteWorker(IncidentParms parms)`.

## Lookup Checklist

- List all comp subclasses: `subcore_src(action="subtypes", target="RimWorld.StorytellerComp")`.
- Inspect `StorytellerCompProperties` fields: `subcore_src(action="subtypes", target="RimWorld.StorytellerCompProperties")`.
- Inspect threat-point calculation: `subcore_src(action="find", target="StorytellerUtility")` and `subcore_src(action="type", target="RimWorld.StorytellerUtility")`.
- Check vanilla `IncidentDef` examples: `subcore_def(action="find", def_type="IncidentDef")`.

## Empirical Pacing & Multi-Seed Testing

- **Test conditions first:** Verify `CanFireNowSub` returns `false` cleanly when map/faction/biome preconditions are unmet (never throw inside `CanFireNowSub`).
- **Measure across seeds:** Run `subcore_scenario` across multiple seeds with `storyteller_only_mode: true` or `fast_mode: true` over 60-180+ in-game days to check:
  - Actual fire rate vs. target MTB / `baseChance`.
  - Cooldown enforcement (`minRefireDays` / `minGreatestPopulation` / `earliestDay`).
  - Threat-point scaling (`IncidentParms.points`) at early, mid, and late colony wealth.
- **Inspect live state:** Call `subcore_link_read(action="storyteller")` during a run to verify active storyteller, recent incidents, and current threat points, and check `subcore_log()` for zero incident exceptions.
