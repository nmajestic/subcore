# RimWorld 1.7 XML Defs Guide

## What Is a Def?

A **Def** is an XML data record inside `<Defs>...</Defs>` that defines a game object or rule (an item, building, recipe, research project, health condition, etc.).

```xml
<?xml version="1.0" encoding="utf-8" ?>
<Defs>
  <ThingDef ParentName="MealBase">
    <defName>MyMod_HeartyStew</defName>
    <label>hearty stew</label>
    <description>A warm, filling stew.</description>
    <statBases>
      <MarketValue>22</MarketValue>
    </statBases>
  </ThingDef>
</Defs>
```

- **Root element:** Always `<Defs>`. Each child tag name is a C# `Def` subclass (e.g. `<ThingDef>`, `<RecipeDef>`).
- **`<defName>`:** Unique identifier scoped per root `Def` type (e.g. a `ThingDef` and a `RecipeDef` may share a `defName`, though prefixing with `MyMod_` avoids collisions across mods).
- **`<label>` / `<description>`:** Player-facing name (lowercase by RimWorld convention; RimWorld capitalizes automatically where needed) and tooltip/inspect text.

## Inheritance (`Name`, `Abstract`, `ParentName`, `Inherit`)

RimWorld supports XML template inheritance so defs can share common fields:

- **`Name="..."`:** Registers an XML node as a reusable parent template (e.g. `Name="MealBase"`).
- **`Abstract="True"`:** Marks a template as non-instantiable—it is only inherited from and never loaded into `DefDatabase<T>`.
- **`ParentName="..."`:** Inherits all child elements and attributes from the named parent template.
- **`Inherit="False"`:** Placed on a child element (e.g. `<comps Inherit="False">`) to replace the parent's element completely instead of merging with it.

**How merging works:**
- **Scalar & nested object fields:** Child elements overwrite the parent's matching tag.
- **Lists (`<li>...</li>`):** Child `<li>` items are **appended** to the parent's list unless `Inherit="False"` is set.
- **Keyed nodes (`<statBases>`, `<costList>`, `<skillRequirements>`):** Child entries overwrite matching keys by tag name and add new keys.
- **Patch timing:** RimWorld applies all `Patches/*.xml` operations **before** resolving `ParentName` inheritance.

## Conditional Loading (`MayRequire` / `MayRequireAnyOf`)

Use `MayRequire` attributes on a Def or child element so it only loads when specific DLCs or mods are active (matched by lowercase `packageId`, **not** display name):

- `MayRequire="Ludeon.RimWorld.Biotech"` — loads only if Biotech is active.
- `MayRequireAnyOf="Ludeon.RimWorld.Ideology,Ludeon.RimWorld.Biotech"` — loads if at least one listed package ID is active.

## Common Def Types & Vanilla Examples

| Def Type | Purpose | Vanilla Examples (`Data/Core/Defs/`) |
| --- | --- | --- |
| `ThingDef` | Items, meals, weapons, apparel, buildings, pawns | `ThingDefs_Items/`, `ThingDefs_Buildings/`, `ThingDefs_Misc/` |
| `RecipeDef` | Crafting, cooking, smelting, medical bills | `RecipeDefs/` |
| `ResearchProjectDef` | Tech tree nodes and prerequisites | `ResearchProjectDefs/` |
| `HediffDef` | Injuries, diseases, implants, status effects | `HediffDefs/` |
| `IncidentDef` | Storyteller events, raids, traders, quests | `IncidentDefs/` |
| `ThoughtDef` | Moodlets and social opinions | `ThoughtDefs/` |
| `FactionDef` | Player and NPC faction templates | `FactionDefs/` |
| `TerrainDef` | Floors, natural ground, bridges | `TerrainDefs/` |
| `CompProperties_*` | Modular behaviors nested inside `<comps>` (`<li Class="CompProperties_...">`) | Inside `ThingDef` entries |

Use `subcore_def(action="find", ...)` to locate exact examples in the active RimWorld install.

## XML-Only Mod Folder Layout

```text
MyMod/
  About/
    About.xml              # <name>, <packageId>, <supportedVersions><li>1.7</li></supportedVersions>
  LoadFolders.xml          # Optional versioned folder routing
  Common/Defs/             # Loaded for all versions (or use 1.7/Defs/ for 1.7-only)
  Common/Patches/          # XPath patches (or 1.7/Patches/)
  Languages/English/DefInjected/  # Optional translation overrides keyed by DefType/defName.field
```
