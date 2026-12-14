# Your First RimWorld 1.7 Mod (Tutorial)

Guide a beginner through building, validating, and spawning their first RimWorld 1.7 mod by doing — every step produces a real result. Keep explanations concrete, and explain jargon (`Def`, `defName`, `ParentName`, `PatchOperation`, `LoadFolders.xml`) in plain English **only** when the user first encounters it.

## 5-Step Beginner Path (XML-First)

1. **Scaffold the mod:** Run `subcore_project(action="new", template="xml")` to create a minimal mod folder with `About/About.xml`, `LoadFolders.xml`, and `1.7/Defs/`. Explain `LoadFolders.xml` as the manifest telling RimWorld which folders load for version 1.7.
2. **Learn from a vanilla item:** Search for a similar vanilla item using `subcore_def(action="search", ...)` and inspect it with `subcore_def(action="get", ...)`. Explain `Def` (a data blueprint) and `ParentName` (borrowing shared defaults so you only write what changes).
3. **Add a custom item:** Create a new XML file in `1.7/Defs/` with a unique `defName` (the item's internal ID, no spaces) and tweak stats, label, and description.
4. **Validate before launching:** Run `subcore_def(action="check")` and `subcore_verify(action="lint")` to catch typos, duplicate `defName`s, or broken references before opening the game.
5. **Deploy and spawn in-game:** Deploy and launch with `subcore_dev(action="deploy", launch=true)`, wait via `subcore_status`, then spawn the item on the map with `subcore_link_act(action="spawn")` so the user sees it working immediately.

## When XML Is Enough vs. C# or Harmony

- **XML Defs (`1.7/Defs/`):** Enough for new items, meals, weapons, apparel, buildings, or recipes that use vanilla behaviors.
- **XML Patches (`1.7/Patches/`):** Use `PatchOperation` rules (`patches` skill) when modifying existing vanilla/DLC defs without copying them.
- **C# (`ThingComp`, `MapComponent`, `JobDriver`):** Introduce only when the mod needs custom per-tick behavior, state, or UI that XML cannot express.
- **Harmony (`harmony` skill):** Last resort — use only when altering vanilla C# logic that has no comp, def, or virtual hook.

For the full step-by-step checklist and plain-language glossary, read [references/first-mod-walkthrough.md](./references/first-mod-walkthrough.md).
