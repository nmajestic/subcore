# ENG-926: RimWorld 1.7 log and config files, and the log format

Linear: [ENG-926](https://linear.app/nmajestic/issue/ENG-926/find-the-log-and-config-files-and-document-the-log-format) · Milestone v0.1.0

Checked on 2026-12-14 against a Steam install of RimWorld `1.7.5028 rev893` on Linux x64.
Every error sample below was produced by **SubcoreProbe**, a throwaway test mod written for this
issue (packageId `subcore.probe`). No real published mod was used. The raw sample logs were
saved locally on the test machine and are **not** committed (see [Samples](#samples)).

Placeholders used throughout:

| Placeholder | Meaning |
|---|---|
| `<ROOT>` | `${XDG_CONFIG_HOME:-$HOME/.config}/unity3d/Ludeon Studios/RimWorld by Ludeon Studios` |
| `<install>` | The game install, normally `~/.local/share/Steam/steamapps/common/RimWorld` (`~/.steam/steam/steamapps/...` is a symlink to the same place) |
| `<src>` | The probe mod's source folder |

## Answer

| Question | Answer |
|---|---|
| Where is the game log? | `<ROOT>/Logs/Player.log`. Only `XDG_CONFIG_HOME` moves it. `-savedatafolder` does **not**, and `-logfile` is ignored. |
| Is the previous run's log kept? | **Yes, one.** At startup `Player.log` is renamed to `Player-prev.log`, replacing the older one. |
| `harmony.log.txt` | `<ROOT>/Logs/harmony.log.txt`, **only** with `HARMONY_DEBUG=1`. Opened in append mode, so it can span several runs. |
| Crash dumps | `<ROOT>/Crashes/yyyy-MM-dd_HH-mm-ss.zip`, written by `Waylith.CrashHandler`. Contains a full memory `core`, which leaks secrets: never upload one as is. |
| `ModsConfig.xml`, `Prefs.xml`, saves | `<ROOT>/Config/ModsConfig.xml`, `<ROOT>/Config/Prefs.xml`, `<ROOT>/Saves/`. All three move with `-savedatafolder`. |
| Log line format | `yyyy-MM-dd HH:mm:ss.fff LEVEL [Category] message`, one header block, multi-line entries. [Regex below](#entry-line). |
| Which mod caused an error? | Sometimes stated (`[Mod Name]` prefix on failed patches, file path), usually inferred (stack frames, defName lookup, Harmony patch lines). Many def errors name **no mod at all**. [Attribution table below](#finding-the-responsible-mod). |

The game's own `Readme.txt` is out of date: it names a `RimWorld` folder and `output_log.txt`.
Neither exists in 1.7.

## Paths

| What | Path | Moved by `XDG_CONFIG_HOME` | Moved by `-savedatafolder` |
|---|---|---|---|
| Current log | `<ROOT>/Logs/Player.log` | Yes | No |
| Previous log | `<ROOT>/Logs/Player-prev.log` | Yes | No |
| Harmony log | `<ROOT>/Logs/harmony.log.txt` | Yes | No |
| Crashes | `<ROOT>/Crashes/` | Yes | No |
| Mod list | `<ROOT>/Config/ModsConfig.xml` | Yes | Yes |
| Prefs | `<ROOT>/Config/Prefs.xml` | Yes | Yes |
| Saves | `<ROOT>/Saves/` | Yes | Yes |
| Local mods | `<install>/Mods/` | No | No |
| Workshop mods | `~/.local/share/Steam/steamapps/workshop/content/294100/<workshop id>/` | No | No |

- **`XDG_CONFIG_HOME`** was confirmed by launching with it set to an empty temp folder: logs,
  config, saves and crashes were all created under it. `<ROOT>` keeps the Unity-era
  `unity3d/Ludeon Studios/...` path even though Unity is gone. When `XDG_CONFIG_HOME` is unset,
  the game falls back to `$HOME/.config` (the empty-string case was not tested).
- **There is no launch script.** The install root holds a native host binary named `RimWorld`.
- **Rotation** was confirmed by comparing `Player-prev.log` with the previous run's
  `Player.log`. Only one previous log is kept.

### Consequences for Subcore

- **Isolated test runs** (ENG-927, ENG-936, ENG-939) must set `XDG_CONFIG_HOME` to a
  per-run folder. That isolates logs, mod list, prefs, saves and crashes in one move, and
  never touches the user's real `ModsConfig.xml`. `-savedatafolder` alone is not enough,
  because the log would still land in the user's real `Player.log`. One folder per test
  setup, reused across runs, is enough and keeps caches warm
  ([findings](../findings/v0.1.0.md#9-a-throwaway-profile-per-run-or-one-per-test-setup)).
- **`-mod=` ignores Workshop mods.** A test run that needs a Workshop dependency (Harmony, in
  practice) cannot get it through `-mod=`. Either write a `ModsConfig.xml` into the isolated
  `<ROOT>/Config/` or make sure the dependency is in `<install>/Mods/`.
- **A failed load rewrites the mod list.** See [Failed load and reset](#failed-load-and-reset).
  This is another reason never to test against the user's real config folder.
- **Concurrent runs collide in `<install>/Mods/`.** Two jobs that each drop a mod with the same
  folder name into the shared `Mods` folder overwrite each other's DLLs. Test mods for
  parallel runs need unique folder names, or a private copy of the install.

### `harmony.log.txt`

- Appears only when `HARMONY_DEBUG=1` is set. A normal run with a failing patch wrote none.
- The Harmony mod points it at `<ROOT>/Logs/`. Plain Harmony, without the mod's settings,
  defaults to the desktop. *(From Harmony's source, not tested.)*
- `HARMONY_LOG_FILE` overrides the path and `HARMONY_NO_LOG` turns it off. *(From Harmony's
  source, not tested.)*
- It is opened in **append** mode. A reader must find the current run's section itself,
  or delete the file before launching.
- It is the only place patched-method names such as `..._Patch1` appear. `Player.log` shows
  patched methods under their normal names.

### Crash dumps (`Waylith.CrashHandler`)

The runtime config sets `System.Runtime.DbgCrashHandler` to `Waylith.CrashHandler`
(see [ENG-925](eng-925-assemblies-and-decompiling.md)). On a fatal crash:

1. Files are written to `<ROOT>/Crashes/.pending/<pid>/`.
2. The folder is moved to `<ROOT>/Crashes/yyyy-MM-dd_HH-mm-ss/`.
3. It is zipped to `<ROOT>/Crashes/yyyy-MM-dd_HH-mm-ss.zip`. The zip is written as
   `.zip.tmp` first, and that **continued after the game process had exited**. A reader must
   wait for the final `.zip` name, not just for the process to end.

The handler keeps at most 10 crashes. *(Read from the handler's code locally, not tested.)*

| File in the zip | Contents |
|---|---|
| `report.txt` | Exception, system, loaded modules, threads, assemblies. Present for a managed crash; absent from an older native crash zip on the same machine. |
| `core.crashreport.json` | Per-thread stacks, plus the managed exception type and message. The best machine-readable source. |
| `Player.log` | A copy of the log at crash time. |
| `system.txt` | Hardware and Vulkan info, **including the machine name**. |
| `core` | A full process memory dump, about 60 MB. |

> **Privacy:** the `core` file is raw process memory. The test dump contained environment
> variables, including a session token. Subcore must never upload, attach or summarise a
> crash zip without dropping `core`, and should strip the machine name from `system.txt`.

## Log format

UTF-8, no BOM, LF line endings.

### Header

Every log starts with a fixed block, then a blank line:

```
=== Waylith log ===
Started:   2026-12-14 03:51:52.092 -08:00
Version:   1.7.5028.893
OS:        Arch Linux (X64)
Runtime:   .NET 10.0.15-waylithclr.dev
Process:   pid 1348883
Log file:  <ROOT>/Logs/Player.log
Command:   <install>/RimWorld.dll -Headless -NoCrashDialog -QuitAfterBoot
```

- **`Started:` carries the only UTC offset in the file.** Entry timestamps are local time
  without an offset. A Steam launch on the same machine logged `+00:00` while direct launches
  logged `-08:00`, so the offset must be read per file, not assumed.
- **`Command:` is the full command line**, including any paths and flags. Treat it as private.
- A normal log contains **no mod list.** It appears only when launched with `-mod=`, as one
  entry: `Running with command line mod list: …`. Otherwise read `ModsConfig.xml`.

### Entry line

Each entry starts with a line of this shape:

```
yyyy-MM-dd HH:mm:ss.fff LEVEL [Category] message
```

Regex (anchored, one capture each for level, category, message):

```
^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) (TRACE|DEBUG| INFO| WARN|ERROR| CRIT)(?: \[([^\]]+)\])? (.*)$
```

- **Level is right-aligned to 5 characters.** ` INFO`, ` WARN` and ` CRIT` have a leading
  space, so there are two spaces after the timestamp for those. Trim the level after matching.
- **Category is the logger, not the mod.** It is optional. Only two category-less entries
  exist: ` INFO Log closed.`, and (from the code, not observed)
  `N earlier log line(s) were dropped (pre-init backlog overflow).`
- **Levels seen** across all sample logs: ` WARN`, `ERROR`, ` INFO`, ` CRIT`. `TRACE` and
  `DEBUG` never appeared; from the code, `DEBUG` is on by default and `TRACE` needs
  `-Verbose`. Keep both in the regex.
- The regex was run over every line of all sample logs plus two normal-launch logs:
  **no line starting with a timestamp failed to match.**

| Category | Source |
|---|---|
| `[Verse]` | The game's `Log.Message` / `Log.Warning` / `Log.Error`. Almost all mod-related lines. |
| `[UnityDebug]` | `Debug.Log*` calls through the Unity compatibility layer. Older mods still use these. |
| `[UnityWorld]` | Exceptions that escape a Unity-style callback (`Update`, etc.) without being caught by the game. |
| `[Crash]` | The fatal-crash entry. |
| `[Vulkan]`, `[VulkanStartup]`, `[GraphicsDevice]`, `[TextureResidency]`, `[GpuCrashDiagnostics]`, `[UnityStubs]`, `[NativeAllocationRuntime]`, … | Engine internals. Treat the category list as open. `[NativeAllocationRuntime]` alone produced over 1,800 warnings in each of two normal logs on the test machine; the filter should drop it by default. |

### Multi-line entries

- An entry runs **until the next line that matches the entry regex.** Messages are written
  raw: embedded newlines, blank lines and leading spaces all appear as is. Do not end an
  entry at a blank line.
- Because messages are raw, a mod that logs text containing a line shaped exactly like an
  entry header would split its own entry. No escape exists in the format, so the parser
  cannot tell; it is rare enough to accept, but the parser must never drop a line it fails
  to attach (append it to the previous entry instead).
- There is **no end marker** for an entry or a stack trace. A clean exit ends the file with
  ` INFO Log closed.`; a log without it is from a run that crashed, was killed, or is still
  running.

### Two kinds of stack trace

One entry can contain either or both, after the message text:

| | Exception stack | Log-call stack |
|---|---|---|
| Indent | 3 spaces, then `at` | 4 spaces, then `at` |
| Frame ending | `in X.dll:token 0x…+0x…`, or `in file.cs:line N` with symbols | `[0x1C]`, then ` in file.cs:N` with symbols (no `line`) |
| When present | Only when an exception was logged | On nearly every `[Verse]` entry, `INFO` included |
| Value | The real cause | Mostly noise. Keep only frames outside the game, which show who called `Log.*` |

Inside an exception stack:

- An inner exception starts with ` ---> ` (one leading space) and its frames end with
  `   --- End of inner exception stack trace ---`.
- When the Harmony mod is active, each exception stack is preceded by a `[Ref XXXXXXXX]` line
  (8 hex digits). It is a hash of the stack and makes a good **dedupe key**. Without the
  Harmony mod there is no such line, so the filter must not depend on it.
- After the frames, the Harmony mod adds one line per patch on each patched method in the
  stack: `    - KIND <harmony id>: <Type.Method> <- <ReturnType> <PatchType>:<Method>(<args>)`
  (4 spaces, then the dash). `KIND` is one of `PREFIX`, `POSTFIX`, `TRANSPILER`, `FINALIZER`,
  `INNER PREFIX`, `INNER POSTFIX`, `INNER FINALIZER`. Only `POSTFIX` was observed; the rest
  are from the Harmony mod's code. Match on `KIND`, not just the dash, because a mod's own
  multi-line message can also contain `    - `.

### Repeats and limits

- **Identical messages are not collapsed.** Three identical errors gave three full entries,
  stacks included. The server-side filter has to dedupe (key: level + message first line +
  `[Ref]` when present).
- `Log.ErrorOnce` / `WarningOnce` log once per integer key per game process (they share one
  key set, and clearing the in-game log does not reset it). Their absence after the first
  occurrence does not mean the problem went away.
- **At 10,000 messages the game stops logging:**
  `Reached max messages limit. Stopping logging to avoid spam.` After that, `Log.*` and
  `Debug.*` write nothing, though the `[Crash]` entry still appeared. The filter must
  surface this line prominently: every later error is invisible.

## Finding the responsible mod

The game adds **no** automatic `(mod: …)` tag to any error seen. Attribution has to come from
the clues below, strongest first.

| Error kind | What identifies the mod |
|---|---|
| Failed XML patch | `[Mod Name]` prefix (the mod's **display name**, not packageId) and a following `file:` line with the full patch file path. Strongest signal. |
| Malformed XML file | The first entry names the file only. A later `…: unknown parse failure` entry has the **full path**. |
| Def parse error (`Exception loading def from file X.xml`) | File name only. Match it against the active mods' `Defs/` folders. |
| Unknown field, missing parent, unresolved cross-reference, missing texture | **No mod and no file.** Only defNames, XML snippets or texture paths. Look the defName or path up in the active mods' defs and textures. |
| `Config error in <defName>` | DefName only, and only logged with dev mode on. |
| Error in a mod class or static constructor | Mod type name in the message (`Error in static constructor of SubcoreProbe.ThrowingStaticCtor`), plus exception frames. |
| Exception inside mod code | The **top exception frame** in a mod namespace/assembly. Without a `.pdb`, frames still end `in SubcoreProbe.dll:token …`, which gives the assembly. Map assembly → mod by scanning each active mod's load folders (`Assemblies/`, and versioned ones such as `1.7/Assemblies/` or those listed in `LoadFolders.xml`). |
| Harmony patch involvement | The ` - POSTFIX <harmony id>: …` lines. They list **every** patch on each method in the stack, so they show who was involved, not who is at fault. Prefer the top exception frame. |
| `Log.Error` / `Log.Warning` from mod code | The first non-game frame in the log-call stack. A `[ModName]` text prefix is just the author's habit and is not reliable. |

Patched methods appear under their normal names in `Player.log`; no `DMD<…>` or `_Patch1`
frames were seen there.

## Error samples

All of these lines were produced by SubcoreProbe. `…` marks trimmed text. Most game-internal
frames are cut; the few kept show frame format only.

### Def and XML errors

```
2026-12-14 03:51:53.904  WARN [Verse] Exception reading MalformedXml.xml as XML: System.Xml.XmlException: The 'ThingDef' start tag on line 3 position 4 does not match the end tag of 'ThingDe'. Line 5, position 5.
[Ref 003D3596]
   at System.Xml.XmlTextReaderImpl.Throw(Exception e) in System.Private.Xml.dll:token 0x6001211+0x27
…
2026-12-14 03:51:54.091 ERROR [Verse] <install>/Mods/SubcoreProbe/Defs/MalformedXml.xml: unknown parse failure
2026-12-14 03:51:54.181 ERROR [Verse] XML error: Could not find parent node named "SubcoreProbe_NoSuchParent" for node "ThingDef". Full node: <ThingDef ParentName="SubcoreProbe_NoSuchParent">…
2026-12-14 03:51:55.618 ERROR [Verse] XML error: <subcoreBogusField>1</subcoreBogusField> doesn't correspond to any field in type ThingDef. Context: <ThingDef ParentName="ResourceBase">…
2026-12-14 03:51:55.619 ERROR [Verse] Exception loading def from file BadDefs.xml: System.ArgumentException: Could not find type named SubcoreProbe.CompProperties_NoSuchClass from node <li Class="SubcoreProbe.CompProperties_NoSuchClass" /> (Parameter 'node')
2026-12-14 03:51:55.619 ERROR [Verse] Exception loading def from file BadDefs.xml: System.ArgumentException: Exception parsing System.Int32 from "notANumber"
 ---> System.FormatException: The input string 'notANumber' was not in a correct format.
2026-12-14 03:51:55.620 ERROR [Verse] Type SubcoreProbe.NoSuchDefType is not a Def type or could not be found, in file BadDefs.xml. Context: …
2026-12-14 03:51:55.959 ERROR [Verse] Could not resolve cross-reference to Verse.ThingDef named SubcoreProbe_NoSuchBench (wanter=recipeUsers)
2026-12-14 03:51:55.959 ERROR [Verse] Could not resolve cross-reference: No RimWorld.SkillDef named SubcoreProbe_NoSuchSkill found to give to Verse.RecipeDef SubcoreProbe_BadReference
2026-12-14 03:51:57.337 ERROR [Verse] Could not load Texture2D at 'SubcoreProbe/MissingTexture' for def 'SubcoreProbe_UnknownField' in any active mod or in base resources.
```

Note that the malformed-XML problem is logged as **`WARN`** first, then `ERROR`. A filter that
keeps only errors still catches it, through the second entry.

Dev mode only (timestamp trimmed):

```
ERROR [Verse] Config error in SubcoreProbe_ConfigError: deliberate config error
```

### Failed patches

```
2026-12-14 03:51:55.620 ERROR [Verse] [Subcore Probe] Patch operation Verse.PatchOperationReplace(/Defs/ThingDef[defName="SubcoreProbe_DoesNotExist"]/label) failed
file: <install>/Mods/SubcoreProbe/Patches/BadPatches.xml
    at Verse.Log.Error(String text) [0x1C]
    at Verse.PatchOperation.Complete(String modIdentifier) [0x34]
…
2026-12-14 03:51:55.621 ERROR [Verse] [Subcore Probe] Patch operation Verse.PatchOperationSequence(count=1, lastFailedOperation=Verse.PatchOperationAdd(/Defs/ThingDef[defName="SubcoreProbe_AlsoMissing"])) failed
file: <install>/Mods/SubcoreProbe/Patches/BadPatches.xml
```

### Warning and multi-line error from mod code

```
2026-12-14 03:51:59.124  WARN [Verse] [SubcoreProbe] warning message
    at Verse.Log.Warning(String text) [0x19]
    at SubcoreProbe.LogCalls..cctor() [0xA] in <src>/Probe.cs:33
…
2026-12-14 03:51:59.124 ERROR [Verse] [SubcoreProbe] multi-line error, line 1
line 2

  line 4 after a blank line, indented
    at Verse.Log.Error(String text) [0x1C]
    at SubcoreProbe.LogCalls..cctor() [0x28] in <src>/Probe.cs:36
```

The blank line and the 2-space-indented line are part of the message. Only the 4-space `at`
lines are the log-call stack.

### Exception in a static constructor

Both stack kinds in one entry: the exception stack (3-space indent, with inner exception) and
then the log-call stack (4-space indent).

```
2026-12-14 03:51:59.139 ERROR [Verse] Error in static constructor of SubcoreProbe.ThrowingStaticCtor: System.TypeInitializationException: The type initializer for 'SubcoreProbe.ThrowingStaticCtor' threw an exception.
 ---> System.InvalidOperationException: SubcoreProbe: deliberate exception in static constructor
[Ref 348DF2B3]
   at SubcoreProbe.ThrowingStaticCtor..cctor() in <src>/Probe.cs:line 68
   --- End of inner exception stack trace ---
[Ref B34811CE]
   at System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(QCallTypeHandle type) in System.Private.CoreLib.dll:token 0x6007e74+0x0
…
    at Verse.Log.Error(String text) [0x1C]
…
```

### Harmony target not found

```
2026-12-14 03:51:59.147 ERROR [Verse] Error in static constructor of SubcoreProbe.Patches: System.TypeInitializationException: The type initializer for 'SubcoreProbe.Patches' threw an exception.
 ---> HarmonyLib.HarmonyException: Patching exception in method null
 ---> System.ArgumentException: Undefined target method for patch method static System.Void SubcoreProbe.NoSuchMethod_Patch::Postfix()
```

### Exception in a Harmony postfix

Caught by the game:

```
2026-12-14 03:51:59.972 ERROR [Verse] Root level exception in Update(): System.InvalidOperationException: SubcoreProbe: deliberate exception in Harmony postfix
[Ref 954E4A40]
   at SubcoreProbe.UIRootUpdate_Patch.Postfix() in <src>/Probe.cs:line 92
   at Verse.UIRoot.UIRootUpdate() in Assembly-CSharp.dll:token 0x600324b+0x29
…
    - POSTFIX subcore.probe: Verse.UIRoot.UIRootUpdate <- Void SubcoreProbe.UIRootUpdate_Patch:Postfix()
    at Verse.Log.Error(String text) [0x1C]
…
```

Escaping the game's own `try`/`catch` (note the different category):

```
2026-12-14 03:51:59.980 ERROR [UnityWorld] [Verse.Root_Entry] Update threw: System.InvalidOperationException: SubcoreProbe: deliberate uncaught exception in Harmony postfix
```

### Fatal crash

```
2026-12-14 03:54:32.629  CRIT [Crash] === CRASH ===
System.InvalidOperationException: SubcoreProbe: deliberate crash on a background thread
[Ref E7C93B87]
   at SubcoreProbe.RootEntryUpdate_Patch.<>c.<Postfix>b__1_0() in <src>/Probe.cs:line 114
```

### Failed load and reset

When SubcoreProbe was loaded **without** Harmony, startup failed and the game logged:

```
 WARN [Verse] Caught exception while loading play data but there are active mods other than Core. Resetting mods config and trying again.
```

- The real cause is in this same entry, but it is marked only `WARN`.
- About 2,200 entries followed, mostly missing textures, all consequences of the reset.
- With `-mod=` the reset mod list was not saved. In a normal launch the game **overwrites
  `ModsConfig.xml`** with the reset list. *(Read from the game's code locally,
  not reproduced on a normal launch.)*

The filter should treat this line as the root cause, report it as an error, and summarise
or drop what follows it.

## What the server-side log filter needs (ENG-938)

1. Read `Started:` for the UTC offset; parse entries with the regex above; treat everything
   until the next entry line as one entry.
2. Split each entry into message, exception stack (3-space `at`, ` ---> `, `--- End of inner`,
   `[Ref]`), Harmony patch lines (` - PREFIX/POSTFIX/…`), and log-call stack (4-space `at`).
3. Drop the log-call stack except frames outside the game's own namespaces. Frames seen
   there: game/engine `Verse`, `RimWorld`, `RimWorldWaylith`, `Waylith`, `Brutal`,
   `UnityEngine`, `UnityStubs`; .NET `System`, `Microsoft`; the Harmony mod `HarmonyMod`
   (and `HarmonyLib` in exception stacks). The game assembly also declares `LudeonTK`,
   `KTrie`, `DelaunatorSharp`, `Gilzoide` and `Ionic`. Derive this list from the symbol
   graph (ENG-925) rather than hard-coding it. Frames named
   `.InvokeMessageMethod_<Full.Type>.<Method>(Closure , Object )` are Unity-style message
   dispatch: strip the prefix and classify `<Full.Type>`, which can be a mod type.
   A mod can declare types in a game namespace, so in exception frames prefer the
   `in X.dll:token` assembly name over the namespace.
4. Drop engine categories by default (`[NativeAllocationRuntime]` especially).
5. Dedupe on level + first message line + `[Ref]`, and report counts.
6. Attribute each entry to a mod using the [table above](#finding-the-responsible-mod),
   marking whether the attribution was stated or inferred.
7. Always surface: the `Reached max messages limit` line, the `Resetting mods config` line,
   any `[Crash]` entry, and a missing ` INFO Log closed.` at the end.
8. Scrub before showing to an agent or uploading: home paths, the `Command:` line, the
   machine name, Steam IDs from console output. Never touch the `core` file in a crash zip.

## Samples

The sample logs are saved on the test machine in `~/subcore-samples/eng-926/` and are not
committed, as the issue asks. They contain home paths and the full command line.

| File | Shows |
|---|---|
| `run1-Player.log` | Every error kind above except config errors and the crash. Start here. |
| `run2-devmode-harmonydebug-Player.log`, `harmony.log.txt` | Dev mode (config errors) and `HARMONY_DEBUG=1`. |
| `run3-noharmony-Player.log` | The failed load and mod-config reset. |
| `run4-spam-crash-Player.log` | The 10,000-message limit, then a crash. |
| `run5-crash-Player.log`, `crash-report/` | A fatal crash and its unzipped report, with `core` removed. |
| `probe-mod/` | SubcoreProbe's source, plus console output of each run with the Steam ID removed. |

SubcoreProbe is a candidate for Subcore's own fixture mods (ENG-1009): it reproduces every
error kind here on demand.

## Not tested

- A windowed (non-headless) launch. An existing log from a normal Steam launch on the same
  machine uses the same header and entry format.
- Harmony's default log path without the Harmony mod, `HARMONY_LOG_FILE`, `HARMONY_NO_LOG`,
  and the 10-crash retention limit were read from source locally, not observed.
