# Writing and Testing RimWorld XML Patches

Use XML patches (`Patches/*.xml`) whenever modifying existing vanilla, DLC, or other mods' defs (e.g. "make steel walls cheaper", tweaking stats, adding comps) — **never** copy and overwrite a vanilla def when a patch works.

## Required Workflow

1. **Inspect raw target XML (`subcore_def`):** Check the def as written (`subcore_def(action="show", target="Wall", mode="raw")`)! **Critical rule:** RimWorld runs XPath patches on the **raw un-inherited XML tree BEFORE `ParentName` inheritance**. If a field lives on a parent (`BuildingBase`), patch the parent OR use `PatchOperationAdd` / `PatchOperationConditional` on the child.
2. **Write the patch (`Patches/*.xml`):** Use standard RimWorld `PatchOperation` classes (`Replace`, `Add`, `Remove`, `Insert`, `AddModExtension`, `AttributeSet`, `Sequence`, `Conditional`, `FindMod`).
3. **Dry-run before deploying (`subcore_verify`):** Run `subcore_verify(action="patch_test", mod="<path>")` (or pass `patch_file`) to test XPaths against the real loaded def tree, inspect match counts and before/after diffs, and catch zero-match XPaths or missing mod dependencies without launching the game.
4. **Validate resulting defs:** Run `subcore_def(action="check", mod="<path>")` and only then deploy with `subcore_dev(action="deploy")`.

For all `PatchOperation` types, conditional mod patching, and common XPath mistakes, read [references/xpath-patches.md](./references/xpath-patches.md).
