# Writing and Verifying RimWorld 1.7 Harmony 3.0 Patches

## Decide If You Even Need Harmony

Before writing a Harmony patch, check if a simpler RimWorld extension point works:
- Changing stats, tags, recipes, or comps on existing defs: use XML `Patches/*.xml` (`patches` skill).
- Adding per-thing behavior or state: subclass `ThingComp` + `CompProperties` (`defs` / `source` skills).
- New buildings, weapons, jobs, hediffs, or map/game behaviors: subclass `Building`, `JobDriver`, `HediffComp`, `MapComponent`, or `GameComponent`.
- Use Harmony only when altering vanilla logic with no comp, def, or virtual hook.

## Patch Kind Hierarchy (Safest First)

1. **Postfix** (default choice): runs after original, reads or adjusts `ref __result`, least conflict-prone.
2. **Prefix**: only when you must adjust inputs before execution or conditionally skip original with `bool` return — never return `false` unnecessarily.
3. **Finalizer**: exception handling or guaranteed cleanup.
4. **Transpiler** (absolute last resort): only when changing a slice inside a large method where prefix/postfix cannot reach.

## Required Workflow (`subcore_harmony`)

1. Inspect the vanilla target first with `subcore_src` (`type`, `source`, `callers`).
2. Generate a valid Harmony 3.0 skeleton with `subcore_harmony(action="patch_new", target="<Type.Method>", patch_kind="postfix")` — never guess parameter names or use parameterless `PatchAll()`.
3. For transpilers, inspect narrow IL first (`subcore_harmony(action="il", target="...", pattern="...")`) and verify a unique 1-hit match with `subcore_harmony(action="transpile_match", target="...", pattern="...")`.
4. Always run `subcore_harmony(action="conflicts", mod="<path>")` and `subcore_harmony(action="patch_check", mod="<path>")` after building and before deploying with `subcore_dev(action="deploy")`.

For Harmony 3.0 project setup, injection rules, and `[HarmonyInfix]`, read [references/harmony3-patterns.md](./references/harmony3-patterns.md).
For transpiler matching, `CodeMatcher`, and RimWorld 1.7 performance rules, read [references/transpilers-and-perf.md](./references/transpilers-and-perf.md).
