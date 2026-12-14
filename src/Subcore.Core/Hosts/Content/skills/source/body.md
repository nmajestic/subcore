# Exploring RimWorld Code via the Symbol Graph

Use `subcore_src` to explore RimWorld 1.7's codebase. **Never** open, read, or grep whole decompiled `.cs` files from `~/.cache/subcore/` when the symbol graph can answer the question in a few lines.

## Required Query Order (Outline First, Single Members Second)

1. **`find`:** Locate candidate types or members by partial name (`subcore_src(action="find", target="CompTick")`). Narrow with `kind` (`type`, `method`, `field`, `property`) or `namespace_filter` (`Verse`, `RimWorld`).
2. **`type`:** Inspect a type's compact outline (base type, interfaces, member signatures — no bodies) before reading any method (`subcore_src(action="type", target="Verse.ThingComp")`).
3. **`callers` / `callees`:** Trace control flow from IL edges (`subcore_src(action="callers", target="Verse.Pawn.Kill")`). Starts at `depth=1`; raise `depth` only when needed. Compiler-generated lambdas, iterators, and async state machines are already attributed to their owning method.
4. **`refs`:** Find exact IL field reads, field writes, or type references (`subcore_src(action="refs", target="Verse.ThingDef.tradeability", kind="read")`).
5. **`overrides` / `subtypes`:** Find every override of a virtual method (`overrides`) or every subclass/implementation of a base type or interface (`subtypes`, e.g. `IExposable`, `ThingComp`, `JobDriver`, `StorytellerComp`).
6. **`source`:** Read **one member's** decompiled C# body (`subcore_src(action="source", target="RimWorld.StorytellerComp_RandomMain.MakeIntervalIncidents")`) or a short `start_line`/`end_line` slice. Never set `whole_type=true` unless explicitly asked.

## Following a Def Field to the C# That Uses It

1. Use `subcore_src(action="find", target="<DefType>.<fieldName>", kind="field")` (or `subcore_src(action="type", target="<DefType>")`) to confirm the exact declaring def class (e.g. `Verse.ThingDef.tradeability` or a `CompProperties_*` field).
2. Run `subcore_src(action="refs", target="<DeclaringType>.<fieldName>", kind="read")` to list every method that reads the field.
3. Inspect only the specific reader method(s) you need with `subcore_src(action="source", target="<ReaderMethod>")`, or walk upstream with `callers`.

## Token Rules

- Respect capped output: if `left_out > 0`, narrow with `namespace_filter`, `kind`, or a more specific `target` instead of blindly cranking `limit`.
- One call per question is usually enough: when `left_out > 0`, use `total` and `breakdown` instead of issuing repeated follow-up queries to recount by namespace or base class.
- If a cold index build returns an `op_id`, wait via `subcore_status(op_id=..., wait_seconds=15)`.

For common RimWorld 1.7 entry points (ticking, ThingComps, jobs and toils, UI windows, saving/exposing, storytellers), read [references/rimworld-entrypoints.md](./references/rimworld-entrypoints.md).
