# Harmony 3.0 Transpilers & RimWorld 1.7 Performance

## Transpiler Workflow (`subcore_harmony`)

Use transpilers only when Prefix, Postfix, Finalizer, and `[HarmonyInfix]` cannot reach the logic inside a large method.

1. **Inspect narrow IL first:**
   Run `subcore_harmony(action="il", target="<Type.Method>", pattern="<C# snippet or symbol>")`. This uses decompiled C# sequence points to return the exact 10–20 IL instructions around the target instead of dumping the whole method.
2. **Verify a unique 1-hit anchor:**
   Run `subcore_harmony(action="transpile_match", target="<Type.Method>", pattern="<instruction pattern>")` and refine until `match_count == 1`.
3. **Fail loudly with `CodeMatcher`:**
   Always chain `.ThrowIfInvalid("...")` on every `MatchStartForward` / `MatchEndForward` / `MatchStartBackward` so future RimWorld updates fail fast with a clear message instead of silently skipping the edit.
4. **Use Harmony 3.0 property matchers:**
   Use `CodeMatch.GetsProperty(...)` and `CodeMatch.SetsProperty(...)` (for example `CodeMatch.GetsProperty(() => default(Pawn).Mood)`) instead of manually matching `get_`/`set_` method calls.
5. **Place every defined label:**
   Every label created with `ILGenerator.DefineLabel()` **must** be attached to an instruction (`.AddLabels(...)` / `CodeInstruction.labels`). Harmony 3.0 rejects transpilers that branch to an unplaced label.
6. **Re-verify after game updates:**
   Run `subcore_harmony(action="transpile_match", mod="<path>", target="<Type.Method>")` against compiled mod assemblies after RimWorld updates to confirm patterns still match uniquely.

## RimWorld 1.7 Performance & Target Reliability

### Hot Methods
For methods called every tick or frame (`Tick`, `CompTick`, `TickRare`, `OnGUI`, `Draw`, `Update`):
- Avoid LINQ queries, `foreach` over non-struct enumerators, delegate/closure allocations, and per-call string formatting.
- Never call `AccessTools.Field`, `AccessTools.Method`, or `Traverse` inside a patch body — cache `FieldInfo`, `MethodInfo`, or `AccessTools.FieldRef<T, V>` delegates in `static readonly` fields (or use `___privateField` injection).

### Targets You Cannot Patch Reliably
- **Tiny methods and simple getters/setters:** the .NET 10 JIT may inline them into callers, so patches may not run everywhere. Prefer patching the caller or using `[HarmonyInfix]` on the caller.
- **Methods without IL:** `abstract`, `extern`, internal calls, and interface methods have no IL body to wrap with Prefix/Postfix.
- **Engine shims (`UnityStubs` / `Waylith`):** native engine code is not patchable and managed stubs are outside `WaylithClr.JitPatchableAssemblies = Assembly-CSharp`; patch game code in `Assembly-CSharp` instead.
- **Static constructors (`.cctor`):** preparing a patch can trigger or interact poorly with type initialization.
- **Methods that always throw:** a Postfix never executes because there is no normal return path; use a Finalizer if cleanup is needed.
