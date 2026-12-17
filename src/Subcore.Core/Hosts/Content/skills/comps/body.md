# RimWorld 1.7 Components (`ThingComp`, `HediffComp`, `MapComponent`, `GameComponent`, `WorldComponent`)

## Choose the Right Component Scope

- **Per-thing state/behavior (`ThingComp` + `CompProperties`)**: attach to `ThingDef.comps` in XML; read `props` via a typed `Props => (CompProperties_Foo)props;` property.
- **Per-hediff state/behavior (`HediffComp` + `HediffCompProperties`)**: attach to `HediffDef.comps`; inspect base signatures via `subcore_src(action="type", target="Verse.HediffComp")`.
- **Per-map state/ticking (`MapComponent`)**: one instance per loaded `Map` (weather, map-wide caches, local timers).
- **Per-save global state (`GameComponent`)**: one instance per save across all maps.
- **Per-planet state (`WorldComponent`)**: one instance per `World` (caravans, factions, global site tracking).

## Lifecycle Hooks & Tick Discipline

Verify exact virtual signatures before overriding using `subcore_src(action="type", target="Verse.ThingComp")` (and `Verse.MapComponent`, `Verse.GameComponent`, `RimWorld.Planet.WorldComponent`).

- `PostSpawnSetup(bool respawningAfterLoad)`: initialize transient caches or register with map/game trackers; guard one-time setup with `!respawningAfterLoad`.
- `PostExposeData()`: persist component fields with `Scribe_Values` / `Scribe_References` / `Scribe_Deep`.
- `CompInspectStringExtra()`: return concise player-facing status text or `null` when inactive.
- `CompGetGizmosExtra()`: yield `Command` gizmos when selected; keep allocations minimal.
- **Tick hooks**: prefer `CompTickRare()` (every 250 ticks) or `CompTickLong()` (every 2000 ticks) over `CompTick()` (every tick). Set `<tickerType>Rare</tickerType>` or `<tickerType>Long</tickerType>` on the parent `ThingDef` only when needed.

## Verification

1. Confirm XML `compClass` and `CompProperties` fields match via `subcore_def(action="fields", target="CompProperties")`.
2. Build with `subcore_dev(action="build")` and verify live spawning, inspection, gizmos, and save/reload behavior.
