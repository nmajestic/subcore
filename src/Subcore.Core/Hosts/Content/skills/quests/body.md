# RimWorld 1.7 Quests, Slate & LordJobs

RimWorld quests are generated from `QuestScriptDef` graphs of `QuestNode`s passing variables through a `Slate`, which emit runtime `QuestPart`s; group AI behavior (raids, visitors, escorts, site defenders) runs on `LordJob` / `LordToil` / `Trigger` state machines.

## Core Types & Defs to Inspect

- **Quest scripts & nodes:** Inspect `subcore_def(action="schema", target="QuestScriptDef")` and `subcore_src(action="subtypes", target="RimWorld.QuestGen.QuestNode")` to see how vanilla quests reserve points, pick factions/pawns, and populate the `Slate`.
- **`Slate` variable passing:** Inspect `subcore_src(action="type", target="RimWorld.QuestGen.Slate")` before naming or reading `SlateRef<T>` fields — mismatched `Slate` keys fail silently or abort quest generation.
- **Runtime quest parts:** Inspect `subcore_src(action="subtypes", target="RimWorld.QuestPart")` for signal-driven state (`inSignal`, `outSignal`, `QuestPart_Delay`, `QuestPart_SpawnWorldObject`).
- **Group AI (`LordJob` / `LordToil` / `Trigger`):** Inspect `subcore_src(action="subtypes", target="Verse.AI.Group.LordJob")`, `Verse.AI.Group.LordToil`, and `Verse.AI.Group.Trigger` to wire transitions cleanly without orphaned pawns.

## Saving & In-Game Testing

- **Save/load safety:** Every custom `QuestPart`, `LordJob`, and `LordToil` is serialized into save files — verify `ExposeData()` with `Scribe_*` calls (`saving` skill) so active quests survive save/reload.
- **Triggering tests:** Deploy with `subcore_dev(action="deploy", launch=true)`, then trigger the quest or incident directly via `subcore_link_act(action="dev_action")` or `subcore_link_act(action="incident")` and check `subcore_log()` for questgen or `ExposeData` errors.
