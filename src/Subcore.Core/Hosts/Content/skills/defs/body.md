# Working with RimWorld XML Defs

Use `subcore_def` to inspect, write, explain, and validate RimWorld 1.7 XML defs without launching the game.

## Required Workflow

1. **Find a vanilla template (`find`):** Search existing defs (`subcore_def(action="find", target="MealSimple", def_type="ThingDef")`) to copy idiomatic structure instead of guessing from scratch.
2. **Inspect final form (`show`):** View the resolved def (`subcore_def(action="show", target="MealSimple", mode="loaded", provenance=true)`) to see inherited values from `ParentName` and official DLC patches, plus where each value came from.
3. **Check valid fields & real behavior (`fields` / `usage`):** List valid XML fields, types, `[LoadAlias]` names, and defaults (`subcore_def(action="fields", target="ThingDef")`); explain what a field actually does in-game by inspecting the C# methods that read it (`subcore_def(action="usage", target="ThingDef.tradeability")`).
4. **Check references (`refs`):** See which defs or `[DefOf]` classes reference a def before changing or removing it (`subcore_def(action="refs", target="Steel")`).
5. **Always validate before deploying (`check`):** Run `subcore_def(action="check", mod="<path>")` after editing XML to catch typos, wrong value types, broken def references, duplicate `defName`s, missing `ParentName`s, and undeclared DLC dependencies before running `subcore_dev(action="deploy")`.

## When to Patch vs. Create a New Def

- **Create a new def (`Defs/*.xml`):** When adding new content (e.g. a new food, weapon, building, or research project).
- **Use a patch (`Patches/*.xml`):** When modifying an existing vanilla, DLC, or mod def (e.g. "make steel walls cheaper"). Use the `patches` skill (`subcore_verify`) instead of copying and overwriting the vanilla def.

## Beginner Note

When the user is new to RimWorld XML, explain `ParentName`, `Abstract="True"`, and each field's in-game effect in plain language backed by `fields` and `usage`.

For a beginner-friendly guide to RimWorld defs, inheritance, and common def types, read [references/defs-guide.md](./references/defs-guide.md).
