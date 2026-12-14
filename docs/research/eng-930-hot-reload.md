# ENG-930: Is hot reload feasible?

Linear: [ENG-930](https://linear.app/nmajestic/issue/ENG-930/check-whether-hot-reload-is-feasible) · Milestone v0.1.0

Checked on 2026-12-14 against a Steam install of RimWorld `1.7.5028 rev893` on Arch Linux x64
(.NET `10.0.15-waylithclr.dev`, Harmony mod `3.0.5.0` with Harmony `3.0.0-rc.11`, niri on Wayland).
Every in-game result below was observed with a throwaway test mod in a private copy of the
install. The test mod is not in this repository, and no game code is quoted here.

This decides whether hot reload goes into 1.0.0, and how
[ENG-980](https://linear.app/nmajestic/issue/ENG-980) builds it.

## Recommendation

**Yes. Put hot reload in 1.0.0, for both XML and C#.** Both build on mechanisms that already
exist: the game's own def reload, and .NET's Edit-and-Continue, which the game's runtime turns
out to support. Subcore adds the glue around them, not a reload engine of its own.

| | Mechanism | What it covers | What still needs a restart |
|---|---|---|---|
| **XML defs** | The game's own dev action, `Verse.PlayDataLoader.HotReloadDefs()`, plus three small fixes that Subcore Link adds | Changed fields on existing defs, inheritance (`ParentName`, `Abstract`), XML patches, recipes and bills, textures, and (with a fix) new defs | Removed defs, defs that code changed at startup, anything that static constructors computed from defs |
| **C#** | .NET Edit-and-Continue: Roslyn makes a delta with `EmitDifference`, Link applies it in game with `MetadataUpdater.ApplyUpdate` | Changed method bodies (including lambdas), new methods, new instance and static fields on live objects, new classes (including ones named in XML), changed signatures (as a new overload) | Changed static initializers, and edits that Edit-and-Continue does not support at all, such as a changed base class. Untested cases are listed under [Not tested](#not-tested) |

Measured on a small mod list (Core, the Harmony mod and the test mod), one edit cycle drops from
**10 to 14 s** for a restart and save load to **about 1 s** for an XML reload or a C# update.
With all five DLCs, a restart into a new map took 24.5 s, and an XML reload 1.2 to 3.4 s.
A restart also loses the camera, selection and open windows, which these times do not count.

What ENG-980 must build, in order of value:

1. **C# deltas.** Keep the exact DLL and PDB that the game loaded as the baseline, make deltas
   from it on every save, check the module version ID (MVID) before sending, and chain the
   baseline across edits. Deploy Debug builds while hot reloading. See [C#](#c-code).
2. **Re-attach Harmony patches** on every updated method that has them, by calling the Harmony
   mod's `HarmonyRegenerate` hook in the same frame, or the patches stop running. See
   [Harmony](#editing-a-method-that-harmony-has-patched).
3. **XML reload** through the game's own entry point, with the three fixes in
   [XML defs](#xml-defs).
4. **Say what needs a restart.** Report removed defs, changed static initializers and rejected
   deltas as "restart required" instead of failing silently.
5. **Report a paused game.** Updates are applied on the main thread, which freezes while the game
   window is not visible. An update sent while the user is in the editor with the game window
   hidden (common on a scrolling compositor like niri) waits until the window is visible again.
   Link should report a queued update as waiting for the game window instead of timing out. See
   [ENG-928](eng-928-game-loop-hooks.md#hazard-the-game-loop-freezes-when-its-window-is-not-visible).

## XML defs

### The game already has a def reload

The dev menu has **General → Hot reload Defs** (`Verse.DebugActionsMisc.HotReloadDefs`, private),
which calls `public static Verse.PlayDataLoader.HotReloadDefs()`. Things and comps also have a
`Notify_DefsHotReloaded()` hook. The reload re-reads the XML of every active mod, re-applies all
patch operations, and writes the new values into the **existing def objects**, so every
reference to a def stays valid and `shortHash` and `index` do not change.

It runs as a long event: the call returns at once, and the reload finishes on a later frame.
It reloads every mod, not one file. The game freezes while it runs, and open windows close.

| Change in the XML | Result after `HotReloadDefs()` |
|---|---|
| `label`, `description` | **Updated** on existing things, recipes and bills. Same def object, same `shortHash`. |
| `statBases` (`MarketValue` 10 → 99, `Mass` 1 → 2) | **Updated.** `GetStatValue` on things already on the map returned the new values. No stale stat cache was seen. |
| `graphicData.texPath` | **Updated** for existing things and new spawns. |
| Recipe `workAmount`, ingredients | **Updated.** Existing bills use the new values, because `bill.recipe` is the same object. |
| A def with `ParentName`, an `Abstract` parent, a `PatchOperation` | **Honored.** Edits to the parent and to the patch file both applied. |
| Broken XML (truncated file) | One error (`unknown parse failure`). That file's defs keep their old values. Fixing the file and reloading recovers. |
| Unknown field, bad cross-reference | Clear errors (`doesn't correspond to any field`, `Could not resolve cross-reference`), **but the rest of the def is applied anyway**: a recipe lost its ingredient until the XML was fixed. |
| **New def** | **Silently ignored.** Fix below. |
| **Edited PNG** (same path) | **Not re-read.** Fix below. |
| **Removed def** | **Stays loaded**, and existing things keep working. A save made now that contains it logs `Could not load reference to Verse.ThingDef named ...` and several `NullReferenceException`s at the next cold load. The map still loaded. |
| A def that **code changed at startup** | **Silently reset** to its XML value (a `stackLimit` set to 77 in code went back to 10). Static constructors are not re-run. |
| An exception during the reload | **Not rolled back.** Errors every frame until restart. This came from a bug in the test's own hook, not from the game. |

Each reload added about 13 MB of managed memory (426 → 530 MB over 8 reloads). That is fine for an
editing session but means long sessions should restart now and then.

### Fixes Link needs

1. **New defs.** A Harmony postfix on `Verse.LoadedModManager.ParseAndProcessXML`, active only when
   its `hotReload` argument is true, adds every def that a mod now has but `DefDatabase<T>` lacks,
   with `DefDatabase<T>.Add`. The reload's later steps then resolve references and generate
   blueprints and frames. Afterwards, give each new def a short hash (private
   `ShortHashGiver.GiveShortHash`) and call `DefDatabase<T>.InitializeShortHashDictionary()`.
   Tested with a new item and a new building: both spawned, the building had its blueprint,
   frame and Architect entry, and save and load in the same session worked. Pick the `Add`
   overload by its parameter type: an ambiguous lookup in the test's first version threw
   mid-reload and broke the game until restart.
   Link does not depend on the Harmony mod to reach the main thread
   ([ENG-928](eng-928-game-loop-hooks.md#decision-for-subcore-link)), so it uses Harmony for this
   fix only when the Harmony mod is loaded. Nearly every mod in development already depends on
   it. Without it, Link reports a new def as "restart required" rather than ignoring it silently.
2. **Textures.** Build a new `Texture2D` from the PNG, put it into
   `ModContentPack.GetContentHolder<Texture2D>().contentList` under the same path, then run the
   reload. Calling `LoadImage` on the existing texture is **not** enough: a pixel readback showed
   the new image but the map still drew the old one. Replaced textures are not in the static
   atlas, so they cost extra draw calls until restart. That cost was not measured.
3. **Validate before reloading.** Because a failing reload is not rolled back, and bad values are
   applied anyway, Link should parse the changed XML files first and refuse the reload with the
   parser's error, before calling `HotReloadDefs()`.

Removed defs and defs changed by code cannot be fixed by a reload. Link should detect them (a
def present before and missing from the XML after; a def whose live value differs from its XML
before the reload) and tell the user to restart.

## C# code

### Edit-and-Continue works in the game

The game's `RimWorld.runtimeconfig.json` sets
`System.Reflection.Metadata.MetadataUpdater.IsSupported` to `false`, and ENG-925 concluded from
that that Edit-and-Continue was off. **In game it is on.**
`MetadataUpdater.IsSupported` returned `true`, with `DOTNET_MODIFIABLE_ASSEMBLIES` unset, and
`MetadataUpdater.ApplyUpdate` worked on the mod assembly that the game had loaded itself from
`Assemblies/`, in the default load context. The runtime fork answers the property natively and
ignores that switch. Do not rely on the config file to decide.

Stock .NET 10 behaves differently, which matters for tests run outside the game. There, updates
need `DOTNET_MODIFIABLE_ASSEMBLIES=debug` and an assembly built without optimization: a Release
build is refused with `The assembly can not be edited or changed.` In the game, both Debug and
Release builds took updates, with or without the variable.

Pipeline used in the test:

1. Build the mod. Keep the DLL and PDB that are deployed. That DLL is the **baseline**.
   `subcore deploy` replaces files by writing a temporary file and renaming it, and the running
   game keeps the old code
   ([ENG-928](eng-928-game-loop-hooks.md#hazard-overwriting-a-loaded-mod-dll-breaks-the-running-game)).
   So after a deploy, the DLL in the mod folder is no longer the one the game loaded. Subcore
   must keep a copy of the DLL and PDB that each running game instance loaded, outside the mod
   folder (for example next to the instance's socket, or in a per-launch cache). A new launch
   starts a new baseline.
2. On a change, rebuild the old `Compilation` with exactly the compiler inputs of that build:
   sources (including MSBuild's generated files in `obj/`), references and options (see
   below). Parse source with an explicit UTF-8 encoding, or emitting fails with `CS8055`.
3. Create the baseline with `EmitBaseline.CreateInitialBaseline` from the deployed DLL. Its
   debug information comes from the PDB's custom debug information (local slot map, lambda and
   closure map, state machine map), and local signatures from the DLL's method bodies.
4. Compare the old and new symbols. Existing methods become `SemanticEditKind.Update`, new
   members and types `Insert`. Call `Compilation.EmitDifference`, which writes three small blobs
   (metadata, IL, PDB; about 2 to 8 KB, 0.3 KB and 1 to 2 KB here).
5. Send the blobs to Link. On the main thread, Link calls
   `MetadataUpdater.ApplyUpdate(assembly, metadata, il, pdb)` (0.1 to 2 ms).
6. Clear the game's type caches (below).
7. Keep `EmitDifferenceResult.Baseline` and the new compilation for the next edit.

| Test | Result |
|---|---|
| Changed method bodies | Applied. Existing objects ran the new code on the next call. |
| Changed body with a lambda that captures `this` | Applied. |
| New instance field used by a changed method | Applied, **including on objects that already existed** (their field starts at its default). |
| New static field | Applied. |
| New class, including a new `ThingComp` named in XML | Applied. No assembly registration needed, but see the type cache below. |
| Changed signature | Applied as a new overload, with callers updated. |
| Changed static initializer | **Not re-run.** The old value stays. |
| Two updates in a row, chaining the baseline | Applied. |
| Editing a method that is itself a Harmony postfix | Applied. The postfix ran the new code (`GenDate.DaysPassed` result 1 → 20 → 30). |
| Delta made from a **different build** of the DLL (Debug vs Release) | **Refused**: `System.InvalidOperationException: The assembly update failed.` The same text came back for garbage bytes, so it never says why. |
| Delta from a plain `dotnet build` DLL and PDB, in game, Debug and Release | Applied. Two chained updates, a new field (its value carried over from update 1 to update 2) and a new class, on a live object. The same check also passed on stock .NET 10 (Debug). |
| **A lambda stored before the update** (for example an event handler) | **Debug: runs the new code. Release: keeps running the old code** until the delegate is created again. |

**Deploy Debug builds while hot reloading.** A Release PDB has no Edit-and-Continue information
(no local slot or lambda maps), so Roslyn cannot tell that a changed lambda is the same lambda,
and delegates that already exist keep the old body. Debug PDBs have both maps. Release still
works for everything else.

**Get the compiler inputs from MSBuild, do not guess them.** The in-game check took the sources,
references and options from MSBuild's `CscCommandLineArgs` output, by running the targets
`ResolveReferences;FindReferenceAssembliesForReferences;CoreCompile`. Without the middle target,
the reference list came back empty. Use the same Roslyn version that built the DLL: with a
different one (SDK 10.0.404 built the DLL, SDK 10.0.114 made the deltas) the updates still
applied, but the rebuilt old compilation no longer matched the DLL byte for byte, which makes
mismatches harder to spot.

**Check the MVID before sending.** `ApplyUpdate` gives the same message for a delta made from the
wrong build as for garbage bytes. Compare the MVID of the baseline DLL that Subcore kept with
`assembly.ManifestModule.ModuleVersionId` in game, and rebuild and restart when they differ.

The runtime reported these update capabilities on stock .NET 10 (`MetadataUpdater.GetCapabilities`,
internal): `Baseline AddMethodToExistingType AddStaticFieldToExistingType
AddInstanceFieldToExistingType NewTypeDefinition ChangeCustomAttributes UpdateParameters
GenericUpdateMethod GenericAddMethodToExistingType GenericAddFieldToExistingType AddFieldRva`.
ENG-980 should read them from the game's runtime and pass them to its edit analysis.

**Type cache.** `Verse.GenTypes` keeps a private `typeCache` that remembers failed lookups, and
`GenTypes.ClearCache()` does not clear it. If an XML file names a class before the update that
adds it, the class stays "not found" until that cache is cleared by reflection. Clear both after
every update.

**What the test pipeline skipped**, and ENG-980 must not: it sent every method as an `Update`
instead of only the changed ones, and it did no rude-edit analysis, so edits the runtime cannot
apply were found only when `ApplyUpdate` refused them. Roslyn's own Edit-and-Continue analysis
(what `dotnet watch` uses) does both. Use it rather than hand-written symbol diffing.

**Load patch code once.** In one run, several copies of a Harmony patch class had been loaded from
bytes, and a late regenerate attached the prefix from a different copy, with its own statics.
Edit-and-Continue updates the one loaded assembly in place, so this only happens if a tool also
loads code with `Assembly.Load(byte[])`. Link should not.

### Editing a method that Harmony has patched

Under RimWorld 1.7 the game installs Harmony's patched bodies itself (see
[ENG-929](../harmony/harmony-3.md#methods-you-cannot-patch-reliably-on-rimworld-17)). When
`ApplyUpdate` changes such a method, the Harmony mod **detaches** its patches from it:

- The new body runs **without** the patches.
- About a second later `Player.log` gets one error:
  `Harmony patches stay inactive until the host regenerates them for System.String CompInspectStringExtra(): System.InvalidOperationException: Harmony input changed. Its stage is detached; explicitly rebuild Harmony patches for ...`
- `UnpatchAll` on that method then throws `Harmony's runtime stage is detached. The host must explicitly rebuild it`.

**Fix: call the Harmony mod's regenerate hook right after the update.** The Harmony mod
registers a static delegate, `Waylith.Injection.Injection.HarmonyRegenerate`
(`Func<MethodBase, bool>`, in `Waylith.Injection.dll`), which rebuilds a method's patches from its
current body. Tested in game on a Release build, on a method with a prefix and a postfix:

| When Link calls `HarmonyRegenerate(method)` | Returns | Patches run | New code runs | Error in `Player.log` |
|---|---|---|---|---|
| In the same frame as `ApplyUpdate` | `true`, 3 to 14 ms | Yes | Yes | **None** (checked 4 s later) |
| Not called | | No | Yes | Yes |
| About 4 s later, after the error | `true`, 4 to 13 ms | Yes | Yes | Already logged once |

After a regenerate, `UnpatchAll` and patching again both work. It returns `false` for a method it
does not manage, so Link can call it for every updated method that `Harmony.GetPatchInfo` lists.

The hook is set by the Harmony mod, not by the game. Link must check that
`Injection.HarmonyRegenerate` is not null, and that it returns `true` for each patched method.
If either check fails, Link reports that the method's patches are inactive and a restart is
required. The in-game checks here used Harmony mod `3.0.5.0`. An older or newer Harmony mod may
not set the hook.

This only affects methods that are both edited and patched, which in practice means a mod that
patches its own code, or two mods under development together. Link must look up
`Harmony.GetPatchInfo` for every method in a delta and re-attach its patches.

### Rejected alternative: load a rebuilt DLL next to the old one

A rebuilt DLL with the same name loads with `Assembly.Load(byte[])` (0.2 ms), each copy in its own
load context, and Harmony can redirect the old methods to the new ones (1 to 3 ms each). It runs
the new code, but **the new DLL has its own copies of every type and static**: `this is CompProbe`
was false, casts to the mod's own types threw, and statics did not carry over. Loading into the
default context instead silently returns the old assembly. `GenTypes` keeps finding the old
types, and each reload leaks the old assembly.

Rewriting the new IL so that its member references point back at the old types fixes the type
problem. Installed with the runtime's `WaylithClr.MethodBodyUpdater`, that handled bodies, lambdas,
new classes and changed signatures in game (about 20 ms per assembly), but it cannot add an
instance field. Done naively, by mapping members by name, it also silently keeps running the
**old** lambda when only a lambda's body changes, because the compiler-generated name stays the
same (seen on stock .NET). Edit-and-Continue does all of this correctly and is supported by the
runtime, so there is no reason to maintain a rewriter.

## Time saved per edit

| | Core + Harmony + test mod | Plus all 5 DLCs |
|---|---|---|
| Restart: quit, start, load a save | 10.7 s, 10.4 s, 14.2 s | 24.5 s (one run, `-quicktest` new map, not a save load) |
| XML reload | 1.0 s the first time, about 0.5 s after | 1.2 to 3.4 s (4 runs) |
| C# delta: compile and apply | about 0.8 s to compile, 0.1 to 2 ms to apply | same |

The restart times exclude the build and getting back to the same place in the game. A large mod
list was not measured. Both restarts and XML reloads grow with it, restarts much more.
After 4 XML reloads and 2 code updates with all DLCs, the game ran 20 s with no errors in
`Player.log` and no crash. That is a short check, not a soak test.

## Not tested

- New virtual overrides, generics, `async` and iterator methods in flight during an update,
  structs, and changed base classes. Roslyn's analysis should classify these; ENG-980 should test
  the common ones (a new override is likely).
- A large mod list, long sessions, and Windows or macOS.
- Whether replacing many textures has a visible draw-call cost.

## How it was tested

The test mod was a `net10.0` class library referencing `Assembly-CSharp`, `UnityStubs` and
`Waylith` from the install, loaded after the Harmony mod. It ran commands on the main thread
through the `MonoBehaviour` queue from [ENG-928](eng-928-game-loop-hooks.md) and answered
over a Unix socket. The game ran from a private copy of the install:

```sh
XDG_CONFIG_HOME=<private dir> ./RimWorld -savedatafolder=<private dir> [-quicktest]
```

`XDG_CONFIG_HOME` keeps `Player.log` and crash dumps out of the user's real config
([ENG-926](eng-926-logs-and-config.md)); `-savedatafolder` alone does not. The game window was
kept visible, because the loop freezes otherwise (ENG-928). 15 runs were made. No
crash dumps were written. Deltas were made by a small console program using the Roslyn compiler
that ships with the .NET 10 SDK.

The stock .NET checks ran in a container with the .NET 10.0.116 SDK, Roslyn 5.0.0 and
`Lib.Harmony` 3.0.0-rc.11.
