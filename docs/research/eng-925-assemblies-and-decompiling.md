# ENG-925: RimWorld 1.7 assemblies, decompiling, and building mods

Linear: [ENG-925](https://linear.app/nmajestic/issue/ENG-925/inventory-17-assemblies-and-test-decompiling) · Milestone v0.1.0

Checked on 2026-12-14 against a Steam install of RimWorld `1.7.5028 rev893` on Linux x64
(`Version.txt`). Every number below was measured on that build. No decompiled game code is
stored in this repository, and none should be: see [Legal](#legal-may-subcore-decompile-locally).

## Answer

| Question | Answer |
|---|---|
| May Subcore decompile the game locally? | **Yes.** The EULA explicitly allows decompiling "for learning purposes, or to use our resources as a basis or reference for a Mod". It forbids redistributing what you extract. |
| Does ICSharpCode.Decompiler produce clean output? | **Yes.** `Assembly-CSharp.dll` decompiles with **0 errors** in about 32 s. `Waylith.dll` has 1 method that fails. |
| Target runtime | **.NET 10** (`net10.0`), CoreCLR on a custom runtime pack `10.0.15-waylithclr.dev`. Mono and Unity are gone. |
| Is there a reference-assembly package for 1.7? | **Yes.** `Krafs.Rimworld.Ref` `1.7.5028` is a **stable** release that matches this game build exactly. A test mod builds against it with no game install. |
| Blockers | **None for v0.1.0.** Risks are listed under [Risks and follow-ups](#risks-and-follow-ups). |

## Install layout and managed assemblies

The game is now a self-contained .NET 10 app: a native host (`RimWorld`), `RimWorld.dll`,
`RimWorld.runtimeconfig.json`, `RimWorld.deps.json`, the whole .NET 10 base class library,
and `libcoreclr.so`, `libclrjit.so` and friends, all in the install root. There is no
`RimWorldLinux_Data/Managed` folder any more. Managed game assemblies sit next to the host.
ENG-924 owns the full install layout; this section covers only the assemblies.

Metadata counts were read with `System.Reflection.Metadata`. "Refs" lists only non-BCL assembly references.

| Assembly | Size | Version | Types | Methods | Role |
|---|---|---|---|---|---|
| `Assembly-CSharp.dll` | 15.6 MB | 1.7.9833.26819 | 16,229 | 91,659 | All game code (`Verse`, `RimWorld`, `LudeonTK`, ...). The assembly mods compile against. |
| `RimWorld.dll` | 0.3 MB | 1.7.5028.893 | 111 | 776 | The entry point and Waylith host glue. References almost everything else. |
| `UnityStubs.dll` | 1.0 MB | 1.0.0.0 | 948 | 7,588 | Re-implements the `UnityEngine` API surface that game code and mods use (`Vector3`, `Rect`, `GUI`, `Mathf`, ...) on top of Waylith. |
| `Waylith.dll` | 1.8 MB | 1.0.0.0 | 964 | 9,006 | The new engine: rendering, graphics and textures (Vulkan), math, input, profiling. |
| `Waylith.*.dll` | 0.05 to 2.8 MB | 1.0.0.0 | | | `AssetBake`, `Injection`, `UnityCompat`, `VideoDecode`, `Windowing`. `Injection` (32 types, including `InjectedFieldAttribute` and `InjectionProcessor`) implements runtime field injection. |
| `RimWorldWaylith.PrepatcherCompat.dll` | 56 KB | 1.0.0.0 | 40 | 141 | Compatibility shim that implements the attribute API of a third-party prepatching mod (injected fields, injected components, free patches) on top of Waylith's field injection. References `0Harmony`, which the game does **not** ship. |
| `Brutal.*.dll` | 22 files | | | | Third-party native-interop libraries (Vulkan, ImGui, FreeType, KTX, Slang, ...). Waylith's dependencies. Not game code. |

`Assembly-CSharp` references `UnityStubs`, `Waylith`, `Waylith.Windowing`, `Waylith.AssetBake`,
`Brutal.Core.Logging`, `Brutal.Vulkan`, `ISharpZipLib` and `com.rlabrecque.steamworks.net`.
Everything targets `.NETCoreApp,Version=v10.0`.

**What Subcore should index:** `Assembly-CSharp` first (it is what mods patch and call), then
`UnityStubs` (mods call it constantly), then `RimWorld.dll` and `Waylith*.dll` on demand.
`Brutal.*`, the BCL and other third-party libraries should be skipped.

## `RimWorld.runtimeconfig.json`

`tfm` is `net10.0`, running on framework `Microsoft.NETCore.App` `10.0.15-waylithclr.dev`.
The `WaylithClr.*` keys are switches in Ludeon's runtime fork. The ones that matter to Subcore:

| Setting | Value | What it means for Subcore |
|---|---|---|
| `WaylithClr.AssemblyNameRedirects` | `UnityEngine*`, `Unity.*`, `Assembly-CSharp-firstpass` → `UnityStubs`; `Unity.Newtonsoft.Json` → (empty); four prepatcher assembly names → `RimWorldWaylith.PrepatcherCompat` | References that mods built for 1.6 make to `UnityEngine.*` are redirected to `UnityStubs`, which is what lets those binaries load. **Indexing:** a reference to `UnityEngine.CoreModule` in a mod must resolve to `UnityStubs` in the symbol graph, or cross-references from older mods break. Subcore should read this key, not hard-code it. |
| `WaylithClr.JitPatchableAssemblies` | `Assembly-CSharp` | Only `Assembly-CSharp` is guaranteed patchable. Together with `JitNoInlinePatchableIntoDynamicMethods`, this suggests methods there are kept from being inlined so Harmony patches stick. Patches on `UnityStubs` or `Waylith` methods may silently miss inlined call sites. *Inference, not tested:* ENG-968 owns confirming it (ENG-928 did not test it, and ENG-929 could not answer it without the game). |
| `System.Reflection.Metadata.MetadataUpdater.IsSupported` | `false` | **Ignored by the game's runtime.** ENG-930 found that `MetadataUpdater.IsSupported` is `true` in game and Edit-and-Continue updates apply. See [ENG-930](eng-930-hot-reload.md#edit-and-continue-works-in-the-game). |
| `WaylithClr.FieldInjection` (+ `FieldInjectionGCDescReserve: 4`) | `true` | The runtime can add fields to loaded types. Fields that mods inject will not appear in the decompiled game and must be indexed from the mod side. |
| `WaylithClr.LaxAssemblyBinding`, `LaxTypeRefResolution`, `LaxMemberSignatures`, `LaxCallvirt`, `LaxInterfaceDispatch`, `LaxPrivateFieldNames`, `LaxInheritedFieldRefs`, `SkipAccessChecks`, `MissingAssemblyTypeLoadException` | `true` | The runtime tolerates references that a stock CLR rejects, including access to private members. A mod that loads in-game can still fail `dotnet build`, and the other way round. Subcore's static checks (ENG-963, ENG-968) must not assume stock CLR rules. |
| `WaylithClr.MonoStringHashCode`, `MonoFloatFormatPrecision` | `true` | Keeps Mono's string hashing and float formatting, presumably so seeds and saves behave as they did on 1.6. Irrelevant to indexing. |
| `System.Runtime.DbgCrashHandler` / `DbgMiniDumpName` | `Waylith.CrashHandler`, `.../Ludeon Studios/RimWorld by Ludeon Studios/Crashes/.pending/%p/core` | Crash dumps go under the game's config folder. Useful to ENG-926 (logs) and ENG-938. |
| `System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization` | `true` | Not relevant to Subcore. |

## Decompiling with ICSharpCode.Decompiler

Tool: `ilspycmd` 11.3.0 (ICSharpCode.Decompiler 11.3), `ilspycmd -p -o <dir> -r <install> <dll>`,
on a 4-core x64 Linux container with the .NET 10.0.116 SDK.

| Assembly | Time | Errors | `.cs` files | Lines | Size on disk |
|---|---|---|---|---|---|
| `Assembly-CSharp` | 32.5 s | 0 | 9,256 | 860,870 | 49 MB |
| `Waylith` | 3.4 s | 1 | 478 | 101,646 | 4.7 MB |
| `UnityStubs` | 1.8 s | 0 | 699 | 63,534 | 3.9 MB |
| `RimWorld` | 0.6 s | 0 | 46 | 14,036 | 0.8 MB |
| `RimWorldWaylith.PrepatcherCompat` | 0.4 s | 0 | 26 | 3,029 | 0.2 MB |
| **Total** | **~39 s** | **1** | **10,505** | **~1.04 M** | **~59 MB** |

Readability of `Assembly-CSharp`:

- 0 `Error decompiling` markers.
- 94 `goto` statements in 860k lines, spread over 37 files (at most 13 in one file). Most functions read like hand-written C#.
- No compiler-generated names (`<>c`, `<>c__DisplayClass`, `<Foo>d__12`) appear in the output: lambdas, iterators and async methods are reconstructed.
- 9 files use `unsafe`.
- Field attributes the game relies on (`[Unsaved]`, `[LoadAlias]`), constants and nullable value types come through intact, in file-scoped namespaces.
- The generated `.csproj` targets `net10.0`, `LangVersion 14.0`, `AllowUnsafeBlocks`.

The one failure is `Waylith.Graphics.GraphicsDevice.CreateInstance` ("Specified method is not
supported"), likely a function-pointer call into Vulkan. ILSpy replaces the body with the error
text, so the indexer must tolerate partial output. It is engine setup code, not API that mods
are expected to call.

**Sizing for the symbol graph (ENG-952):** about 18,300 types and 109,000 methods across the
five assemblies worth indexing. `Assembly-CSharp` holds 16,229 of the 18,292 types (89%) and
91,659 of the 109,170 methods (84%). A full decompile fits in about
60 MB of text and under a minute, so ENG-951 can decompile everything once per game build and cache
it; there is no need to decompile lazily per type.

## Legal: may Subcore decompile locally?

**Yes, for local use.** From the `EULA.txt` shipped with 1.7.5028 (section "MODS"):

> You're allowed to 'decompile' our game assets and look through our code, art, sound, and other
> resources for learning purposes, or to use our resources as a basis or reference for a Mod.
> However, you're not allowed to rip these resources out and pass them around independently.

The same EULA defines a Mod as something that "doesn't contain a substantial part of our Software,
including our code". The "one key rule" also forbids distributing any part of the Software.

Rules this sets for Subcore:

1. Decompile on the user's machine, from the user's own install, into a local cache outside the repo.
2. Never commit, publish, package or upload decompiled source, the cache, or game DLLs. This includes CI artifacts, issue attachments and test fixtures.
3. Tool output may quote small excerpts to the user, as a reference for their mod. It must not export whole files or bundles.
4. CI must build against reference assemblies (below), never against copied game DLLs.

ENG-999 should re-check this before Subcore goes public.

## Building a 1.7 mod

A 1.7 mod is an SDK-style class library targeting `net10.0`. The old `net472` / `net48` and
`UnityEngine.dll` references are gone. The game redirects `UnityEngine*` to `UnityStubs` at
load time, so old binaries still load. New builds should reference `UnityStubs` directly.

Both projects put the project at `YourMod/Source/<Project>/<Project>.csproj` and build into
`YourMod/1.7/Assemblies/`. The game's `ModUpdating.txt` shows `YourMod/Assemblies/`, but a DLL there
loads for every game version ([ENG-924](eng-924-install-and-mod-layout.md#where-assemblies-go)).
The builds below were originally run with the `Assemblies/` output; only the path changed. Both were built
successfully on 2026-12-14 with the .NET 10.0.116 SDK. The test mod subclasses `Verse.Mod`,
overrides `DoSettingsWindowContents(UnityEngine.Rect)` and adds a `ThingComp`; the option A
build also declared a Harmony postfix against `Lib.Harmony.Ref`.

### Option A: reference assemblies (no game install; use for CI, `subcore new` and `adopt`)

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <OutputPath>../../1.7/Assemblies</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Krafs.Rimworld.Ref" Version="1.7.5028" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
```

`Krafs.Rimworld.Ref` 1.7.5028 (published 2026-12-04) ships 69 reference assemblies under
`ref/net10.0`, including `Assembly-CSharp`, `UnityStubs`, `Waylith*`, `RimWorld` and
`RimWorldWaylith.PrepatcherCompat`. It keeps private members, so publicizers work.
Its `Assembly-CSharp` has the same version (1.7.9833.26819) and type and method counts as the
installed game.

### Option B: the local game install

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <OutputPath>../../1.7/Assemblies</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <!-- Default Steam path on Linux; override with -p:RimWorldDir=... -->
    <RimWorldDir Condition="'$(RimWorldDir)' == ''">$(HOME)/.local/share/Steam/steamapps/common/RimWorld</RimWorldDir>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Assembly-CSharp" HintPath="$(RimWorldDir)/Assembly-CSharp.dll" Private="false" />
    <Reference Include="UnityStubs" HintPath="$(RimWorldDir)/UnityStubs.dll" Private="false" />
    <Reference Include="Waylith" HintPath="$(RimWorldDir)/Waylith.dll" Private="false" />
  </ItemGroup>
</Project>
```

`Private="false"` (or `ExcludeAssets="runtime"` in option A) is required. Shipping game DLLs in
`Assemblies/` redistributes game code, which the EULA forbids. On earlier versions a duplicate
game assembly in a mod also broke loading. Whether the 1.7 runtime tolerates it is untested, and
it should not be relied on. If the compiler reports `CS0012` for a type in another game
assembly (for example `Waylith.Windowing`), add that DLL the same way.

### Harmony

The game does not ship `0Harmony.dll`, yet `RimWorldWaylith.PrepatcherCompat` references it and
contains a `HarmonyReapply` type. So the runtime expects Harmony to be supplied by a mod at
runtime. This was not tested in game. At build time, reference
`Lib.Harmony.Ref` and do not copy it to the output. The test mod built against
`Lib.Harmony.Ref` `3.0.0-rc.11`; the latest stable `Lib.Harmony` is `2.4.3`. Which major version
1.7 mods should target is ENG-929's question.

## Risks and follow-ups

1. **The reference package trails Steam's unstable branch.** Stable `Krafs.Rimworld.Ref` 1.7.5028 matches the current stable game, but `-unstable` builds up to `1.7.5037-unstable` already exist. A mod pinned to a stable package that calls an API only on the unstable branch builds locally (option B) and fails in CI (option A), or the other way round. Mitigation for ENG-985 (`new`) and ENG-1009 (CI): pin the package to the game build in `Version.txt`, and have `subcore doctor` warn when they differ. Avoid floating `1.7.*-*`, which silently pulls unstable builds.
2. **The package is a single-maintainer community project.** Built-in templates should fall back to option B when the package for the installed build is missing, not fail.
3. **The runtime is a Ludeon fork** (`10.0.15-waylithclr.dev`) with lax binding and access checks. Static analysis that assumes stock CLR rules will report false errors. Tracked by ENG-963 and ENG-968.
4. **Patchability is scoped to `Assembly-CSharp`.** Not yet tested in game: ENG-968 owns it.
5. ~~No hot reload via metadata updates (`MetadataUpdater.IsSupported: false`).~~ **Superseded:** ENG-930 found that the game's runtime ignores this switch and Edit-and-Continue updates apply in game. See [ENG-930](eng-930-hot-reload.md#edit-and-continue-works-in-the-game).
6. **One Waylith method does not decompile.** The indexer must accept error bodies without failing the run (ENG-951).

## How to reproduce

```sh
dotnet tool install -g ilspycmd
RW=~/.local/share/Steam/steamapps/common/RimWorld
cat "$RW/Version.txt" "$RW/RimWorld.runtimeconfig.json"
time ilspycmd -p -o /tmp/rw-decomp/Assembly-CSharp -r "$RW" "$RW/Assembly-CSharp.dll"   # keep output out of any repo
grep -rc "Error decompiling" /tmp/rw-decomp | grep -v ':0$'
curl -s https://api.nuget.org/v3-flatcontainer/krafs.rimworld.ref/index.json
```
