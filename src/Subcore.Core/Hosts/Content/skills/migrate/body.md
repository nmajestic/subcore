# Migrating a Mod Between RimWorld Builds

Use Subcore's impact analyzer to identify and fix breaking vanilla/def changes across RimWorld builds without reading full decompiled files.

## Migration Workflow

1. **Run impact analysis first:**
   Call `subcore_diff(action="impact", from_build="<old>", to_build="<new>", mod="<path>")`.
   This classifies every referenced symbol, Harmony target, and XPath/def into:
   - `broken`: Removed or incompatible targets that will fail to compile, patch, or load.
   - `at_risk`: Changed signatures, renamed fields, or modified defs that need inspection.
   - `ok`: Unchanged targets. Skip these to save tokens.
2. **Fix `broken` items first, then `at_risk`:**
   - For C# / Harmony changes, query narrow symbol diffs with `subcore_diff(action="code", type="...")` (or `ns="..."`) instead of dumping whole classes.
   - For XML / def changes, query specific def types with `subcore_diff(action="defs", def_type="...")`.
3. **Re-verify everything:**
   - `subcore_verify(action="lint", mod="<path>")` and `subcore_verify(action="patch_test", mod="<path>")`
   - `subcore_harmony(action="patch_check", mod="<path>")`
   - `subcore_dev(action="build", mod="<path>")` followed by `subcore_dev(action="deploy", mod="<path>", launch=true)` and `subcore_log()` summary check.

## Delegation

- For multi-file migrations across large mods, delegate the systematic `broken` / `at_risk` fix pass to the `migrator` subagent.
