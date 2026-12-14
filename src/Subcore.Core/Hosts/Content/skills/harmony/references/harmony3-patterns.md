# RimWorld 1.7 Harmony 3.0 Patterns & Rules

## Project Setup (`net10.0`) & `About.xml`

RimWorld 1.7 runs on .NET 10 and does not ship Harmony itself; mods get Harmony 3.0 at runtime from `brrainz.harmony`.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputPath>../../1.7/Assemblies</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Lib.Harmony.Ref" Version="3.0.0-rc.11" PrivateAssets="all" />
    <!-- Reference Assembly-CSharp.dll, UnityStubs.dll, Waylith.dll with <Private>false</Private> -->
  </ItemGroup>
</Project>
```

- **Never ship `0Harmony.dll`** with a mod; use `Lib.Harmony.Ref` with `PrivateAssets="all"` pinned to the version bundled by the Harmony mod.
- In `About/About.xml`, declare both `<modDependencies>` and `<loadAfter>` for `brrainz.harmony`:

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

## Explicit Assembly Registration

Always pass the assembly explicitly:

```csharp
new Harmony("your.mod.id").PatchAll(typeof(ModEntry).Assembly);
```

Parameterless `PatchAll()`, `PatchAllUncategorized()`, `PatchCategory(string)`, and `UnpatchCategory(string)` are `[Obsolete]` in Harmony 3.0 because .NET 10 inlining can infer the wrong calling assembly.

## Strict Harmony 3.0 Injection Checks

Harmony 3.0 validates injected parameter types when applying patches and rejects definite mismatches immediately:

- **`__instance`**: type as the original's declaring type (or a base type / `object`); use `ref` **only** when the declaring type is a `struct`.
- **`ref __result`**: match the original's exact return type (never on `void` methods, and never an interface type for a value-type return).
- **`__state`**: use `out` in Prefix and matching type in Postfix/Finalizer.
- **`___privateField`**: exact field name after `___` and compatible type.
- **Original arguments**: name injections after the exact original parameter names (use `subcore_src` or `subcore_harmony(action="patch_new")` — never guess). Use `ref` only on real `ref`/`out` arguments, `__result`, `__state`, or struct `__instance`.
- **Never** put `ref` on value-only injections like `__originalMethod` or `__args` (rejected in 3.0).
- **Never** emit `[HarmonyUncheckedReferenceBinding]`; it disables these checks and risks runtime failures.

## Targeting Overloads, Special Methods & Generics

- **Overloads**: pass `new[] { typeof(Pawn), typeof(DamageInfo) }` (or `ArgumentType[]` for `ref`/`out`/`pointer` parameters) in `[HarmonyPatch(typeof(T), nameof(T.Method), new[] { ... })]`.
- **Special methods**: use `MethodType.Getter`, `MethodType.Setter`, `MethodType.Constructor`, `MethodType.StaticConstructor`, `MethodType.Enumerator`, or `MethodType.Async`.
- **Generic methods**: implement `static MethodBase TargetMethod()` returning `AccessTools.Method(typeof(T), nameof(T.GenericMethod)).MakeGenericMethod(typeof(ConcreteArg))` (avoid patching open generics directly).

## `[HarmonyInfix]` & `[HarmonyOuter]` (New in 3.0)

Use `[HarmonyInfix(...)]` combined with `[HarmonyPrefix]`, `[HarmonyPostfix]`, or `[HarmonyFinalizer]` to patch a single call, property get/set, field read/write, `newobj`, or constant **inside** a specific outer method without affecting other callers:

```csharp
[HarmonyPatch(typeof(OuterType), nameof(OuterType.OuterMethod))]
[HarmonyInfix(typeof(InnerType), nameof(InnerType.TargetHelper))]
[HarmonyPostfix]
static void Postfix(ref int __result, [HarmonyOuter] Pawn outerArg) { /* ... */ }
```

- Prefer `[HarmonyInfix]` over patching tiny inlined helpers or writing a transpiler when only one call site needs adjustment.
- `[HarmonyOuter]` reads an argument of the outer method; use `subcore_harmony(action="il")` to confirm the target operation exists in the outer method's IL (`ldflda` is not a `FieldRead`).

## Ordering & Conflict Avoidance

- Use `[HarmonyPriority(Priority.Low)]`, `[HarmonyBefore("other.mod.id")]`, and `[HarmonyAfter("other.mod.id")]` when ordering matters.
- Avoid returning `false` from a `bool` Prefix unless you truly must suppress vanilla and all lower-priority prefixes; prefer Postfix adjustments to `__result`.
