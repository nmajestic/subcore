# Harmony 3.0 changes that affect Subcore tooling

Research for ENG-929. Last checked on 2026-12-14.

RimWorld 1.7 runs on .NET 10. The game does not ship Harmony itself ([ENG-925](../research/eng-925-assemblies-and-decompiling.md#harmony)): mods get Harmony 3.0 at runtime from the community Harmony mod, which they depend on. This page lists what changed from Harmony 2.x and what Subcore's patch skeleton generator and conflict detector must do about it.

> [!WARNING]
> Harmony 3.0 is still a prerelease. The facts here were checked against **3.0.0-rc.11**, which is the latest on NuGet and what Harmony mod 3.0.5.0 (released 2026-12-12) bundles for RimWorld 1.7. The API can still change before 3.0.0. The tests in [`tests/Harmony3Facts`](../../tests/Harmony3Facts) check every fact marked ✅. CI runs them against rc.11 and against **rc.5**, the oldest release candidate that has every API this page relies on. When a new release candidate breaks a fact, a test fails.

## The short list

### The patch skeleton generator must

1. **Target `net10.0`** in an SDK-style csproj, with `AppendTargetFrameworkToOutputPath=false` and `GenerateDependencyFile=false`. See [Referencing Harmony 3.0](#referencing-harmony-30-in-a-csproj).
2. **Compile against `Lib.Harmony.Ref`, pinned to the version the Harmony mod bundles** (3.0.0-rc.11 today), with `PrivateAssets="all"`. Never ship `0Harmony.dll` with a mod. Compiling against a newer release candidate than the game loads can produce a mod that builds but fails with `MissingMethodException` in game. Keep the pin in one place so it can be bumped when the Harmony mod updates.
3. **Add a load-after dependency on the Harmony mod** in `About.xml`.
4. **Pass the assembly to `PatchAll`**: `new Harmony(id).PatchAll(typeof(ModEntry).Assembly)`. The overloads that infer the caller (`PatchAll()`, `PatchAllUncategorized()`, `PatchCategory(string)`, `UnpatchCategory(string)`) are `[Obsolete]` because .NET 10 inlining can make them pick the wrong assembly. ✅ Generated code never calls them. Subcore's own checks should flag calls to them in mod code. Do not turn CS0618 into an error: that would also break the build on every `[Obsolete]` game API.
5. **Type `__instance` as the original's declaring type** (or a base type of it) and **`__result` as the original's exact return type**. Harmony 3 rejects definite mismatches when the patch is applied. ✅ Use `ref` only on `__result`, `__state`, `__instance` of a struct and real arguments. Never use `ref` on value-only injections such as `__originalMethod` or `__args`. ✅
6. **Name argument injections after the original's parameters.** Harmony matches them by name, and names come from the game assembly the user points Subcore at. Do not guess them.
7. **Never emit `[HarmonyUncheckedReferenceBinding]`.** It switches off the new checks for a patch method. Treat it as something a person adds on purpose.
8. **Warn when the target is likely to be inlined**: property getters and setters, and other methods with a body of a few IL instructions. Offer to patch the caller instead, or to use an Infix on the caller. See [Methods you cannot patch reliably](#methods-you-cannot-patch-reliably-on-rimworld-17).
9. **Generate transpilers that fail loudly.** Use `CodeMatcher` with `ThrowIfInvalid`, and `CodeMatch.GetsProperty` / `SetsProperty` for property access. ✅ Every label a transpiler defines must be placed on an instruction, or Harmony rejects the patch. ✅

### The conflict detector must

1. **Read the registry, not the mods.** `Harmony.GetAllPatchedMethods()` lists every patched method in the process, and `Harmony.GetPatchInfo(method)` returns its patches, whichever Harmony instance applied them. ✅ The registry is also shared by all Harmony copies in the process, so it covers every mod. That part comes from Harmony's docs ("Mixed Harmony versions" on the Injection checks page), not from a test. Read it once all mods have finished loading, because mods can patch later.
2. **Skip entries that have no patches.** A patch that Harmony rejected leaves an empty entry: `GetPatchInfo` is not null, `Owners` is empty, and `GetAllPatchedMethods()` still lists the method. ✅
3. **Read all seven lists** on `Patches`: `Prefixes`, `Postfixes`, `Transpilers`, `Finalizers`, `InnerPrefixes`, `InnerPostfixes` and `InnerFinalizers`. `InnerFinalizers` is new in 3.0. ✅
4. **Index Infix patches twice.** An Infix is registered on the *outer* method that contains the call, not on the member it targets. ✅ Record it under the outer method, and under its target:
   - a method target is in `patch.innerMethod.Method` (and `innerTarget` is null) ✅
   - a property, field, constructor or constant target is in `patch.innerTarget` (`Kind`, `Member`, `ConstantValue`) ✅
   - `positions` says which occurrences inside the outer method are patched (empty means all).
5. **Report each patch with `owner`, `priority`, `before`, `after` and `index`**, which decide the run order. ✅ `index` is the order in which patches were added, counted per list. ✅ `owner` is the Harmony ID, which is free text. Map a patch to its mod through `patch.PatchMethod.DeclaringType.Assembly` instead. `DeclaringType` can be null, for example for a `DynamicMethod` returned by a patch factory. Fall back to `owner` then.
6. **Flag `patch.uncheckedReferenceBinding`** as a risk. Such a patch skipped the type checks and can still fail at runtime. ✅
7. **Use only APIs that exist in the version the game loads.** Subcore Link runs inside the game against the Harmony mod's copy. Everything above exists since 3.0.0-rc.5, and the tests prove it on rc.5. `CodeMatch.GetsProperty` does not exist in rc.3.

## What changed from Harmony 2.x

Sources: the Harmony source diff from `v2.4.3` to `v3.0.0-rc.11`, the [v3 documentation](https://harmony.pardeike.net/v3/) and the Harmony mod's release notes.

### Patch attributes

- `[HarmonyPatch]`, `[HarmonyPrefix]`, `[HarmonyPostfix]`, `[HarmonyTranspiler]`, `[HarmonyFinalizer]`, `[HarmonyPriority]`, `[HarmonyBefore]` and `[HarmonyAfter]` are unchanged.
- **New `[HarmonyInfix(...)]`** patches one operation *inside* a method: a call, a property get or set, a field read or write, a `newobj`, or a constant. It is combined with `[HarmonyPrefix]`, `[HarmonyPostfix]` or `[HarmonyFinalizer]`. Other callers of the target are not affected. ✅
- **New `[HarmonyOuter]`** on an Infix parameter reads an argument of the outer method.
- **New `[HarmonyInline]`** asks Harmony to copy a small Infix patch body into the patched method.
- **New `[HarmonyUncheckedReferenceBinding]`** turns off the reference type checks for one patch method. ✅
- `HarmonyMethod` gains `innerMethod`, `innerTarget`, `infixOuterBody` and `uncheckedReferenceBinding`.
- `MethodType` gains members for the C# 11 to 14 operators: `OperatorUnsignedRightShift`, the `OperatorChecked*` operators and the compound assignment operators such as `OperatorAdditionAssignment` (values 37 to 64). Values 0 to 36 are unchanged.
- `HarmonyPatchType` gains `InnerFinalizer`.

### Prefix, postfix, finalizer and transpiler signatures

The shapes are the same as in Harmony 2. What changed is that Harmony 3 **checks injected parameters when you apply the patch** and rejects a definite mismatch. Harmony 2 accepted it and failed later, when the patched method ran.

| The patch asks for | Harmony 3 |
| --- | --- |
| `__instance` of a class unrelated to the original's | Rejected ✅ |
| `__result` of a type the return value can't be (for example `ref string` for an `int` method) | Rejected ✅ |
| `__result` of an interface type, for a value type return | Rejected |
| `ref MethodBase __originalMethod`, `ref object[] __args` | Rejected ✅ |
| `object __instance`, `object __result` | Accepted ✅ |
| A wider or possibly compatible reference type | Accepted. It is not cast, so it must be right at runtime |
| `___field` or an injected delegate on a static original, where the first argument stands in for the instance | Rejected if there is no first argument, or its reference type definitely can't hold the instance |

A rejected patch changes nothing for that method. ✅ The error names the original, the patch method, the parameter, and the supplied and requested types. Depending on where the check fails, the exception is a `HarmonyException` or an `ArgumentException`, so callers should not rely on its type.

Other changes:

- **Transpilers** that branch to a label that no instruction carries are rejected (since rc.5). ✅
- **Stack validation:** on .NET 10, Harmony can reject transpiled IL whose paths reach an instruction with different stack depths (`Harmony.ValidateStack`, environment variable `HARMONY_VALIDATE_STACK`). The RimWorld 1.7 Harmony mod no longer rejects these, because the game checks the IL itself and accepts what worked on 1.6.
- **`ref` arguments as `ref object`** now copy the boxed value back after the patch returns (fixed in rc.6). If two patch parameters write the same argument, the last one wins.
- `AccessTools.IsNetCoreRuntime` is now true on .NET 5 and later, and `IsNetFrameworkRuntime` is false there.

### CodeMatcher

- `CodeMatcher` has **no API changes** between 2.4.3 and 3.0.0-rc.11. Its source file is unchanged.
- `CodeMatch.GetsProperty(...)` and `CodeMatch.SetsProperty(...)` are new. They take a `PropertyInfo` or a lambda such as `() => default(Pawn).Mood` and match the accessor call. ✅
- `CodeMatch.opcodes` stays `[Obsolete]` as in 2.4.3. Use `opcodeSet`.

## Listing active patches at runtime

```csharp
foreach (var method in Harmony.GetAllPatchedMethods())
{
    var info = Harmony.GetPatchInfo(method);
    if (info is null || info.Owners.Count == 0)
        continue; // A rejected patch leaves an empty entry

    // Prefixes, Postfixes, Transpilers, Finalizers,
    // InnerPrefixes, InnerPostfixes, InnerFinalizers
    foreach (var patch in info.InnerPrefixes)
    {
        // The Infix is on `method` and targets one of:
        MemberInfo? target = patch.innerMethod?.Method ?? patch.innerTarget?.Member;
        // patch.innerTarget?.Kind, patch.innerTarget?.ConstantValue, positions
    }
}
```

Other useful calls: `harmony.GetPatchedMethods()` (one Harmony ID), `Harmony.HasAnyPatches(id)`, `Harmony.GetOriginalMethod(replacement)` and `Harmony.VersionInfo(out var current)`, which tells you which Harmony versions are loaded.

Patch state is shared between Harmony copies in one process, and it has a format version. A method with an unchecked patch uses format 5. An older Harmony refuses to update a method in a newer format. In RimWorld every mod uses the Harmony mod's copy, which is one more reason never to ship `0Harmony.dll`.

## Referencing Harmony 3.0 in a csproj

This is checked: it builds on the .NET 10 SDK, and no `0Harmony.dll` ends up in the output.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <!-- The csproj sits at <mod>/Source/<Project>/, so this is <mod>/1.7/Assemblies. -->
    <OutputPath>../../1.7/Assemblies</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
  </PropertyGroup>
  <ItemGroup>
    <!-- Match the version the Harmony mod bundles. Reference assembly only, never copied. -->
    <PackageReference Include="Lib.Harmony.Ref" Version="3.0.0-rc.11" PrivateAssets="all" />
    <!-- Plus the game references: Assembly-CSharp.dll, UnityStubs.dll and Waylith.dll
         from the RimWorld 1.7 install, each with <Private>false</Private>. -->
  </ItemGroup>
</Project>
```

`Lib.Harmony` with `ExcludeAssets="runtime"` also works. `Lib.Harmony.Ref` is the better choice because it has no runtime asset to leak. The 1.7 game references replace the Unity DLLs: `Assembly-CSharp.dll`, `UnityStubs.dll` and `Waylith.dll`. `using UnityEngine;` still compiles against the stubs.

In `About.xml`, the mod depends on the Harmony mod and loads after it. Naming this one mod is an approved exception to the project's no-specific-mods rule ([decision](../findings/v0.1.0.md#decisions-made)):

```xml
<modDependencies>
  <li>
    <packageId>brrainz.harmony</packageId>
    <displayName>Harmony</displayName>
  </li>
</modDependencies>
<loadAfter>
  <li>brrainz.harmony</li>
</loadAfter>
```

## Methods you cannot patch reliably on RimWorld 1.7

RimWorld 1.7 does not detour most methods the way Harmony 2 did. Since Harmony mod 3.0.2 (Harmony rc.5), the game is a **method-body host**: Harmony builds the patched body, and the game's runtime installs it in place of the original. The Harmony mod's source shows which methods the host takes. It declines a method that is not a method or constructor, is abstract, has no IL body, takes variable arguments, is `synchronized`, lives in a collectible assembly, is a partially open generic, or has locals the runtime can't express (such as function pointer locals). Declined methods fall back to Harmony's detour. Players can force the detour for everything with `-harmony-detours` or `HARMONY_DETOURS=1`, so tooling must not assume the host.

| Case | What happens | Tooling rule |
| --- | --- | --- |
| **Inlined methods** (small getters, setters and helpers) | With the detour fallback (`-harmony-detours` / `HARMONY_DETOURS=1`), a caller compiled *before* the patch keeps its inlined copy and never sees the patch. ✅ Under the 1.7 host (`1.7.5028 rev893`), game/engine DLLs ship without ReadyToRun (`R2R = False`, `ManagedNativeHeader == 0`), `WaylithClr.JitPatchableAssemblies` is `Assembly-CSharp`, and `WaylithClr.JitNoInlinePatchableIntoDynamicMethods` is `True`. In live probes (both `Verse.GenMath.PositiveMod` inside `Assembly-CSharp` and a tiny mod-local helper outside it, warmed up before patching), both pre-JITted and fresh callers observed the postfix (`pre=4`, `post_existing_caller=1004`, `post_fresh_caller=1004`). Because players can still force detours and tiny targets remain sensitive to JIT/tiering behavior, keep warning on tiny targets. | Generator warns on tiny targets. Detector flags tiny targets as "may not run everywhere". |
| **Methods without IL** (`extern`, internal calls, abstract and interface methods) | Harmony has nothing to copy, and the host declines them. Prefixes and postfixes need a body. Only a transpiler that supplies a whole new body works. | Generator refuses these and suggests patching a caller. |
| **Engine-side code** in `Waylith` / `UnityStubs` | Native code is not .NET and cannot be patched. Managed methods in `UnityStubs` and `Waylith` live outside `WaylithClr.JitPatchableAssemblies` (`Assembly-CSharp`). In `1.7.5028 rev893`, postfixes on both small and non-trivial managed methods (`UnityEngine.Mathf.Clamp`, `UnityEngine.Mathf.PerlinNoise`, `Waylith.Math.Mathf.Clamp`, `Waylith.Math.Mathf.SmoothDamp`) applied and ran for both pre-JITted and fresh callers, though they remain outside the supported `Assembly-CSharp` host list and may change with the shim. | Patch game code (`Assembly-CSharp`), not the stubs; detector warns when targeting `UnityStubs` or `Waylith`. |
| **Generic methods** | Under the 1.7 host, a patch on a generic definition reaches every instantiation, and a patch on one closed instantiation runs only for that one. With the detour, shared generic code could make a patch leak to other instantiations. Partially open generics are declined and keep the detour. | Detector reports generic patches against the definition. |
| **Static constructors** | Preparing a patch can run the static constructor too early. The 1.7 host replaces a type initializer's body without running it, but the detour fallback does not. | Generator warns. |
| **Methods that always throw** | A postfix never runs, because there is no normal return. | Generator warns when adding a postfix. |
| **Infix targets that don't occur** | Harmony rejects an Infix whose selector matches nothing in the outer method. A field read through its address (`ldflda`, as in `"x" + field` on an `int`) is not a `FieldRead`. ✅ | Generator reads the outer method's IL to pick the right target kind and position. |

**Edit-and-Continue detaches patches.** When `MetadataUpdater.ApplyUpdate` changes the body of a patched method, the 1.7 host stops running its patches and logs `Harmony patches stay inactive until the host regenerates them`. Calling `Waylith.Injection.Injection.HarmonyRegenerate(method)` in the same frame re-attaches them. Measured in game for [ENG-930](../research/eng-930-hot-reload.md#editing-a-method-that-harmony-has-patched).

### Measured in RimWorld 1.7.5028 (ENG-968)

Checked on **2026-12-14** against **RimWorld `1.7.5028 rev893`** with **Harmony Mod `v3.0.5.0` (`Harmony v3.0.0.0-rc.11`)**:

- **ReadyToRun (PE headers):** `Assembly-CSharp.dll`, `UnityStubs.dll`, `RimWorld.dll`, `Waylith.dll`, `Waylith.Injection.dll`, and `RimWorldWaylith.PrepatcherCompat.dll` all have `CLR_Flags=0x00000001` and `ManagedNativeHeader=(rva=0x0, sz=0)` (`R2R=False`). Only the bundled `System.Private.CoreLib.dll` ships ReadyToRun (`CLR_Flags=0x0000000c`, `ManagedNativeHeader=(rva=0x106b0, sz=220)`, `R2R=True`).
- **Inlining & pre-JITted callers (`Assembly-CSharp` vs mod-local):** With `WaylithClr.JitPatchableAssemblies = Assembly-CSharp` and `WaylithClr.JitNoInlinePatchableIntoDynamicMethods = True`, both `Verse.GenMath.PositiveMod(int, int)` (8 IL instructions, in `Assembly-CSharp`) and a mod-local `PositiveModLocal(int, int)` (outside `Assembly-CSharp`) were warmed up (`200,000` calls + `50 ms` + `200,000` calls) before applying a `+1000` postfix. Both returned `pre=4`, `post_existing_caller=1004`, and `post_fresh_caller=1004` (`patches=1`).
- **`UnityStubs` & `Waylith` patching:** Postfixes (`+100`) on `UnityEngine.Mathf.Clamp(int, int, int)` (`pre=5`, `post_existing=105`, `post_fresh=105`), `UnityEngine.Mathf.PerlinNoise(float, float)` (`pre=0.8362`, `post_existing=100.8362`, `post_fresh=100.8362`), `Waylith.Math.Mathf.Clamp(int, int, int)` (`pre=5`, `post_existing=105`, `post_fresh=105`), and `Waylith.Math.Mathf.SmoothDamp(...)` (`pre=0.0048`, `post_existing=100.0048`, `post_fresh=100.0048`) all applied and executed.
- **Tooling takeaway:** Keep the existing warnings for tiny/inlinable targets (since `-harmony-detours` / `HARMONY_DETOURS=1` disables the host and JIT tiering/inlining can still vary) and for targeting `UnityStubs` / `Waylith` (outside `WaylithClr.JitPatchableAssemblies`).

## Sources

- Harmony source, `v3` branch, tags `v2.4.3`, `v3.0.0-rc.5` and `v3.0.0-rc.11`: <https://github.com/pardeike/Harmony/tree/v3>
- Harmony v3 documentation: <https://harmony.pardeike.net/v3/> ("What's new in v3", "Injected values", "Injection checks", "Runtime edge cases", "Host Harmony in a runtime")
- Lib.Harmony on NuGet: <https://www.nuget.org/packages/Lib.Harmony>
- RimWorld 1.7 mod update guide: <https://rimworldwiki.com/wiki/Modding_Tutorials/RimWorld_1.7_Mod_Updates>
- Harmony mod source and releases: <https://github.com/pardeike/HarmonyRimWorld> (v3.0.5.0 bundles 3.0.0-rc.11; `Source/RuntimeILPatching.cs` defines which methods the 1.7 host takes)
