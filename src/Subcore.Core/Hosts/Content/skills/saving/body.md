# RimWorld 1.7 Saving & Persistence (`IExposable`, `Scribe_*`)

## `ExposeData()` & Scribe Primitives

Every persistent class (`ThingComp`, `MapComponent`, `GameComponent`, `WorldComponent`, custom `IExposable` objects) saves and loads through `ExposeData()` / `PostExposeData()`:

- **`Scribe_Values.Look(ref field, "key", defaultValue)`**: primitives, `string`, `enum`, `Color`, `IntVec3`. Always pass an explicit `defaultValue` so newly added fields load safely on older saves.
- **`Scribe_Defs.Look(ref defField, "key")`**: `Def` references (saved by `defName`).
- **`Scribe_References.Look(ref thingOrPawn, "key")`**: non-owning references to `ILoadReferenceable` objects owned elsewhere. Never use `Scribe_References` for objects that are not also saved by `Scribe_Deep` or the map/world.
- **`Scribe_Deep.Look(ref obj, "key")`**: owned `IExposable` instances (must have a parameterless constructor).
- **`Scribe_Collections.Look(ref listOrDict, "key", LookMode.Value | LookMode.Deep | LookMode.Reference | LookMode.Def)`**: guard against `null` collections after `LoadVars` / `PostLoadInit`.

## Avoiding Save Corruption & Reference Leaks

1. Verify `LookMode` and `Scribe_*` overloads via `subcore_src(action="type", target="Verse.Scribe_Collections")` and `Verse.IExposable`.
2. Never store `Thing`, `Pawn`, or `Map` references in static fields without clearing them on game exit/load; keep per-save state in `GameComponent` or `MapComponent`.
3. When removing or renaming a saved field in an update, handle `Scribe.mode == LoadSaveMode.LoadingVars` cleanly so existing saves do not throw or lose state.

## Verification

1. Exercise persistence with `subcore_link_act(action="save_reload")` (or a `save_and_reload` step in `subcore_scenario`).
2. Inspect `subcore_log` after reload to confirm zero `Scribe` warnings, unresolved reference errors, or null-collection exceptions.
