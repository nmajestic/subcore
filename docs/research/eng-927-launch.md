# ENG-927: Launching RimWorld 1.7 from the command line

Linear: [ENG-927](https://linear.app/nmajestic/issue/ENG-927/figure-out-how-to-launch-the-game-from-the-command-line) · Milestone v0.1.0

Checked on 2026-12-14 against a native Linux Steam install of RimWorld `1.7.5028 rev893`
(Waylith engine, Vulkan) with all five expansions, on Arch Linux with an NVIDIA RTX 2050 and an
AMD Radeon 660M. Every launch used Subcore's own probe mod (`subcore.launchprobe`, source in
[`research/launch/launchprobe/`](../../research/launch/launchprobe/)) and no other mod. Launches
ran on a private copy of the install (`--game <copy>`), so the real `Mods` folder and the
player's config were never changed. The sample output below shows the default paths a normal
user would see. Flags were found by listing the strings in the shipped assemblies. No game code
was decompiled for this issue and none is quoted.

`<game>` is the game folder. `<ROOT>` is
`${XDG_CONFIG_HOME:-$HOME/.config}/unity3d/Ludeon Studios/RimWorld by Ludeon Studios`
(see [ENG-926](eng-926-logs-and-config.md)).

## Answer

**One command does it.** [`research/launch/rwlaunch.py`](../../research/launch/rwlaunch.py)
launches the game with a chosen mod list in an isolated profile, goes straight to a test map,
waits until the map is live, then closes the game. Pass the mods under test with
`--mods <id>,<id>`. A warm run with only the probe:

```
$ research/launch/rwlaunch.py --window hidden
game     /home/<user>/.local/share/Steam/steamapps/common/RimWorld (1.7.5028 rev893)
profile  /home/<user>/.cache/subcore/profiles/test
mods     ludeon.rimworld, ludeon.rimworld.royalty, ludeon.rimworld.ideology, ludeon.rimworld.biotech, ludeon.rimworld.anomaly, ludeon.rimworld.odyssey, subcore.launchprobe
argv     -quicktest -NoWindow
log      /home/<user>/.cache/subcore/profiles/test/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/Logs/Player.log
defs 6.8s  menu 7.5s  new-game 11.7s  map-ready 16.4s  (from log timestamps)   exit 17.6s (wall clock)
stop     sigterm   exit-code 0   log-closed yes   errors 0
result   ok
```

| Question | Answer |
|---|---|
| Direct launch or through Steam? | **Directly.** Run `<game>/RimWorld`, a native .NET host. That gives Subcore the real process id, its own environment and its own arguments. Launching through Steam hides both: the game becomes Steam's child, so Subcore has no pid and cannot set `XDG_CONFIG_HOME` per run. ENG-926 has a log from a normal Steam launch; launching through Steam with test arguments was not tried. |
| Does it work without Steam running? | **Yes, for local mods.** With the Steam client fully closed, the game reached the test map with the probe in 17.5 s and 0 errors. It logged two `SteamAPI.Init() failed` warnings and nothing else about Steam. Workshop mods probably do **not** load with Steam closed (see [Without Steam](#without-steam)). |
| Quick test map | **`-quicktest`** goes straight to a small generated colony map. Dev mode is **not** required. |
| Dev mode | `<devMode>True</devMode>` in `<ROOT>/Config/Prefs.xml`. There is no flag for it. |
| Log path | No flag works. `-logfile` is ignored and `-savedatafolder` does not move the log ([ENG-926](eng-926-logs-and-config.md)). Only `XDG_CONFIG_HOME` moves it. |
| Isolating a test run | **Set `XDG_CONFIG_HOME` to a Subcore profile folder**, one per test setup and reused across runs (see [Load times](#load-times)). That moves config, mod list, saves, logs, crashes and the game's own caches together. `-savedatafolder=` moves only config and saves, so two runs would share one `Player.log`. |
| Setting the mod list | **Write `ModsConfig.xml` into the isolated profile.** `-mod=` also works, but only for mods in `<game>/Mods`: it skips Workshop mods with a warning. List the expansions in **release order**, or `-quicktest` fails. |
| Minimised, hidden, headless | `-NoWindow` hides the window and still renders on the GPU. `-Headless` starts no graphics device. There is no minimise or no-focus flag; `-NoWindow` covers that need. |
| Software Vulkan (lavapipe) | **Works.** With only Mesa's software driver visible ([setup](#running-without-a-gpu)), the game picked `llvmpipe`, used its lowest graphics tier, and reached the map in 27.2 s fresh and 17.4 s warm, with 0 errors. The rendered picture was not checked. |
| No GPU at all | **`-Headless` works with no Vulkan driver at all**: map ready in 14.8 s, 0 errors. |
| VM | **Not tested.** Software Vulkan and driverless headless runs cover the "no usable GPU" case a VM usually has. A real VM run belongs to [ENG-1001](https://linear.app/nmajestic/issue/ENG-1001). |
| Knowing when loading has finished | **The game logs nothing when the map is ready.** The probe mod logs `[SubcoreLaunchProbe] map-ready` on the first frame the game updates the map. |
| Clean shutdown | **`SIGTERM` closes the game cleanly**: exit code 0 and `Log closed.`, 0.3–0.4 s after the signal with graphics. The probe can also quit through the game's own shutdown. Fall back to `SIGKILL` on the process group. After a crash, send nothing and wait for the crash report. |
| Typical load time | **16 s** to a live map with a warm profile, **23 s** with a fresh one (averages of three windowless runs each). |
| Debugger | **Attaching works** without root, and breakpoints in a mod work once it is built with symbols. Tested with `netcoredbg`. |
| New in 1.7 | `-mod=`, `-Headless`, `-NoWindow`, boot diagnostics, Vulkan selection and fallback flags, and direct debugger attach (Doorstop is gone). See [Flags](#flags). |

## How the prototype works

1. Find the game through the Steam libraries, as in [ENG-924](eng-924-install-and-mod-layout.md).
2. Find the installed expansions: every `<game>/Data/*` folder except Core whose `steamAppId`
   is one of the `dlcappid` values in `appmanifest_294100.acf`. Sort them by `steamAppId`,
   which gives release order. A manifest with no `dlcappid` values means the base game only.
   If the manifest cannot be read (as with a copied install), every `Data` folder is used, with
   a warning. Workshop mods count as available only when `appworkshop_294100.acf` lists them as
   installed, because the game asks Steam for subscribed items rather than scanning the folder
   ([ENG-924](eng-924-install-and-mod-layout.md)).
3. Lock `<profile>.lock` for as long as the game runs. The game process inherits the lock, so
   a second run, or a `--fresh` run, on the same profile is refused even after `--keep-open`
   returns. `--fresh` only deletes a folder holding the launcher's `.subcore-profile` marker.
4. Write `<profile>/unity3d/…/Config/ModsConfig.xml` and set `devMode` and `runInBackground`
   in `Prefs.xml`, keeping any other prefs from earlier runs. The mod order is described in
   [Mod list](#mod-list).
5. Start `<game>/RimWorld -quicktest` with `XDG_CONFIG_HOME=<profile>`, in its own process
   group, with `<game>` as the working directory.
6. Follow `<profile>/…/Logs/Player.log`. The launcher opens it only when its header names the
   game's pid, and keeps the handle open. Times come from the log's own entry timestamps,
   measured from the header's `Started:` line.
7. Check the probe's `active-mods` line against the requested list, and fail at once if a
   requested mod did not load.
8. Stop when the probe reports the map, when a fatal line appears, when the game exits, or at
   the timeout. Then send `SIGTERM` to the process group, and `SIGKILL` after a grace period.
   A run that needed `SIGKILL` is reported as `forced`, not `ok`. If the launcher itself gets
   `SIGTERM`, `SIGHUP` or Ctrl-C, it stops the game first.

Options cover every variant measured below: `--window hidden|headless`, `--mod-list flag`
(use `-mod=`), `--stop probe`, `--no-quicktest` (stop at the main menu), `--keep-open`,
`--fresh` and `--no-dlc`. Run `--help` for the full list.

The probe is built against the local install
([ENG-925](eng-925-assemblies-and-decompiling.md) option B, `net10.0`) and copied into
`<game>/Mods/SubcoreLaunchProbe`. Neither the game's DLLs nor the built probe are committed.

```
dotnet build -c Release research/launch/launchprobe/Source -p:RimWorldDir=<game>
research/launch/rwlaunch.py --install-probe      # copies the probe, then exits
```

## Launching

### Direct launch

`<game>/RimWorld` is a native host for the game's own .NET 10 runtime
(`10.0.15-waylithclr.dev`, with `libcoreclr.so` loaded from `<game>`). The log header records it
as `Command: <game>/RimWorld.dll …`.

- The game's `Readme.txt` and `Notes for Linux Users.txt` mention start scripts that do not
  exist in 1.7. Ignore them.
- `--help` and `-h` print nothing and just start the game. There is no usage text.
- `<game>/steam_appid.txt` (`294100`) is what lets Steamworks start outside a Steam launch
  when Steam is running.

### Without Steam

With every Steam process closed, the run was normal apart from these two warnings:

```
[Steamworks.NET] SteamAPI.Init() failed. Possible causes: Steam client not running, …
```

Expect Workshop features (subscribing, uploading) to be unavailable. Workshop mods on disk
probably do **not** load either: the game finds them by asking Steam for the user's
subscribed items, not by scanning the folder ([ENG-924](eng-924-install-and-mod-layout.md)).
This was not tested. A test run that must work without Steam needs its Workshop dependencies
copied into `<game>/Mods`. The launcher's `active-mods` check turns a missing dependency into
a failed run instead of a silent one.

### Several games at once

Two games ran side by side with different profiles. Both reached the map and closed cleanly.
Two things are still shared:

- `<game>/Mods`. Two runs that deploy a mod under the same folder name overwrite each other's
  files. This happened during this research: another research probe used the same folder name
  and package id, so this probe was renamed to `subcore.launchprobe`.
- The GPU. Times stretch badly when two games generate maps at the same time.

### What `XDG_CONFIG_HOME` also changes

`XDG_CONFIG_HOME` is read by other libraries too: the Vulkan loader looks for user layer
settings under it, and fontconfig looks for user font config under it. A test run therefore
ignores those per-user settings. No difference was seen in these runs, but keep it in mind if a
test run behaves differently from the player's normal launch.

## Flags

**Tested** means a run on this build confirmed the behaviour. Untested rows are present in the
shipped assemblies; their behaviour comes from the
[1.7 modding notes](https://rimworldwiki.com/wiki/Modding_Tutorials/RimWorld_1.7_Mod_Updates),
from a sibling research doc, or is inferred from the flag's name.

| Flag | What it does | Tested |
|---|---|---|
| `-quicktest` | Skip the menu and start a small generated colony map. Dev mode not needed. | Yes |
| `-mod=<id>;<id>` | Run with this mod list instead of `ModsConfig.xml` (comma or semicolon separated). Core and every installed expansion are always added. Logs `Running with command line mod list: …` and leaves `ModsConfig.xml` byte-for-byte unchanged. A mod outside `<game>/Mods` is skipped with `-mod: '<id>' is not in the local Mods folder, ignoring`. The game also has a `-mod: no installed mod matches '<id>'` message for unknown ids. | Yes |
| `-savedatafolder=<path>` | Moves `Config/` and `Saves/` only. Not enough for isolation. | Yes |
| `-NoWindow` | Creates the graphics device but never shows a window. Renders normally. Lower case (`-nowindow`) works too. | Yes |
| `-Headless` | No graphics device and no window. Works with no Vulkan driver installed. Logs one `UnityStubs` "Stub!" warning for a drawing call: do not use it for anything visual. | Yes |
| `-QuitAfterBoot`, `-ScreenshotAfterBoot`, `-MemoryReportAfterBoot` | Act once boot finishes, before any map. Not useful for "map ready". | `-QuitAfterBoot` in ENG-926 |
| `-NoCrashDialog` | No crash dialog, for unattended runs. | In ENG-926 |
| `-WindowSize=<w>,<h>`, `-WindowPos=<x>,<y>` | Initial window size and position. | No |
| `-Verbose`, `-NoFileLog`, `-NoFileLogCallstacks` | Log detail, and whether `Player.log` is written. | No |
| `-NoSteamOverlayInput` | Skip the Steam overlay input hook. | No |
| `-gpu` | Appears to pick a GPU when several are present (the engine has preferred-GPU name and uuid settings, and the log lists each GPU with its uuid). Value syntax unknown. | No |
| `-ResetVulkanFallback`, `-NoVulkanFallback`, `-NoVulkanLayers`, `-EnableVulkanValidation`, `-EnableGpuAssistedValidation` | Vulkan startup control and validation. See [Vulkan fallback](#vulkan-fallback). | No |
| `-AssetPack`, `-NoAssetPack`, `-BakeModAssetPacks=<mod folder>` | Asset pack overrides, and baking a mod's asset pack ([ENG-924](eng-924-install-and-mod-layout.md)). | No |
| `-WaitForExitingPid=<pid>` | Wait for an earlier game process to exit before starting. | No |
| `-logfile` | Ignored. | Yes (ENG-926) |

`-quicktest`, `-mod=` and `-savedatafolder=` are read by the game itself. The rest are read by
the Waylith engine or its host.

### Vulkan fallback

When a launch fails during Vulkan startup, the engine starts later launches at a more
conservative "fallback stage". The player's own profile on the test machine was at stage 3,
which disables implicit Vulkan layers such as the Steam overlay and capture tools. The game
says so at startup:

```
WARN [VulkanStartup] Vulkan fallback stage 3: a previous launch only booted at this stage, -ResetVulkanFallback clears it.
```

The stage is stored in `<ROOT>/VulkanFallbackStage.txt`, so a fresh isolated profile starts at
stage 0; no isolated profile in these tests had the file. If test runs crash in Vulkan startup
when the player's normal launches do not, this is the first thing to compare.

## Mod list

### `ModsConfig.xml` in the profile (recommended)

```xml
<?xml version='1.0' encoding='utf-8'?>
<ModsConfigData>
  <version>1.7.5028 rev893</version>
  <activeMods>
    <li>ludeon.rimworld</li>
    <li>ludeon.rimworld.royalty</li>
    <li>ludeon.rimworld.ideology</li>
    <li>ludeon.rimworld.biotech</li>
    <li>ludeon.rimworld.anomaly</li>
    <li>ludeon.rimworld.odyssey</li>
    <li>subcore.launchprobe</li>
  </activeMods>
  <knownExpansions>
    <li>ludeon.rimworld.royalty</li>
    …
  </knownExpansions>
</ModsConfigData>
```

- Use **package ids**, lowercased. Workshop mods and local mods both work.
- List every installed expansion under `knownExpansions`, or the game shows a "new expansion"
  dialog.
- **Expansions must be in release order.** With them in alphabetical order (Odyssey before
  Royalty), defs came out wrong and the quicktest map generation threw a
  `NullReferenceException` (in the starting reading policies). The game then sat on an error
  screen. In release order there were 0 errors. This was reproduced on a fresh and a warm
  profile. The `steamAppId` values in the expansions' `About.xml` give release order:
  Royalty 1149640, Ideology 1392840, Biotech 1826140, Anomaly 2380740, Odyssey 3022790.
- The prototype puts any requested mod that lists Core in its `loadBefore` ahead of Core (a
  Harmony library mod does this), then Core, the expansions, and the remaining mods in the
  order given. Full sorting by every mod's `loadBefore` and `loadAfter` is
  [ENG-937](https://linear.app/nmajestic/issue/ENG-937).
- Because the profile is isolated, writing this file never touches the player's own mod list.
  A failed load can make the game **rewrite** the file with a reset list
  ([ENG-926](eng-926-logs-and-config.md)), so write it fresh before every run.

### `-mod=`

`-mod=` is simpler for a list made only of local mods, and it never writes `ModsConfig.xml`.
It does not replace the config file for Subcore:

- It skips Workshop mods, and Harmony usually comes from the Workshop. A test run that needs
  a Workshop dependency cannot use `-mod=`.
- It always adds every installed expansion, so it cannot test a mod without an expansion.

Subcore writes an isolated profile anyway, so the config file costs nothing extra. Keep
`-mod=` as an option for local-only lists. With `-mod=` the game sorts the list itself, so where
it puts a mod that asks to load before Core was not checked.

## Knowing when the game is ready

There is no vanilla line for "map ready". After `Initializing new game with mods:` and the mod
list, a clean quicktest run logged nothing more until shutdown. `-QuitAfterBoot` and its
siblings act at the end of boot, so they cannot help either.

The probe adds four lines, and the launcher also watches for game lines that mean the run
cannot succeed:

| Line | Meaning | Source |
|---|---|---|
| `[SubcoreLaunchProbe] defs-loaded` | All defs loaded; startup is nearly done | Probe, static constructor run at startup |
| `[SubcoreLaunchProbe] active-mods=<ids>` | The mods actually active, in load order. The launcher fails the run if a requested mod is missing | Probe, right after `defs-loaded` |
| `[SubcoreLaunchProbe] menu-ready` | Startup loading has finished and the main menu is next | Probe, callback queued to run when the startup load finishes |
| `Initializing new game with mods:` | Map generation started | Game |
| `[SubcoreLaunchProbe] map-ready size=WxH ticks=N` | The map exists and the game is updating it | Probe, first `MapComponentUpdate` |
| `Exception from asynchronous event` | A load step threw; the game stays open on an error screen | Game. **Fail fast.** |
| `Resetting mods config and trying again` | The mod list was rejected | Game. **Fail fast.** |
| `[Crash] === CRASH ===` | Fatal crash | Game. **Wait for the crash report.** |

- `MapComponentUpdate` runs every frame while the game runs, paused or not. Its first call
  shows the map has finished generating. It does **not** prove anything was drawn:
  `-Headless` reaches it with no graphics device.
- `defs-loaded` comes several seconds before the menu on a fresh profile (7 s against 15 s).
  Stopping the game at `defs-loaded` took 7 to 8 s, against about 1 s at `menu-ready`, so
  `--no-quicktest` waits for `menu-ready`.
- On the fail-fast test (expansions in the wrong order), the launcher gave up 8.2 s after
  launch on a warm profile and 15.1 s on a fresh one, instead of waiting for its timeout.

Subcore Link ([ENG-972](https://linear.app/nmajestic/issue/ENG-972)) will replace the probe
with a real readiness event over its socket ([ENG-973](https://linear.app/nmajestic/issue/ENG-973)).
Until then, the launcher needs the probe installed in `<game>/Mods`.

## Shutting down

| Method | Exit code | `Log closed.` | Time |
|---|---|---|---|
| `SIGTERM` to the process group | 0 | Yes | 0.3–0.4 s from the signal with graphics (timed outside the launcher); up to 3 s headless |
| Probe calls the game's own shutdown (`--stop probe`) | 0 | Yes | About 0.5 s from map-ready |
| `SIGKILL` | killed | No | Immediate. Last resort; reported as `forced`. |

- Clean exits log many `[NativeAllocationRuntime] … was not freed before shutdown` warnings.
  They are harmless; the log filter should drop them ([ENG-926](eng-926-logs-and-config.md)).
- **After a crash, do not signal the game.** The crash handler keeps writing the report after
  the game process ends ([ENG-926](eng-926-logs-and-config.md)). Wait for the process to exit,
  then for a new `<ROOT>/Crashes/*.zip` (not `.zip.tmp`). Signal only if the process is still
  alive after a grace period. The prototype does this, but no real crash was triggered in
  these runs. See [Real crashes](#real-crashes) for later tests.
- Start the game in its own process group (`setsid`) so `SIGTERM` reaches any helper processes.

### Real crashes

Added by ENG-941, which crashed the game on purpose with `-NoWindow -NoCrashDialog`, on the same
build and machine:

| Crash | `[Crash]` line in the log | Crash report | Game ends by itself |
|---|---|---|---|
| Unhandled exception on a background thread | Yes | Yes | Yes |
| Bad memory access in native code | **No** | Yes | Yes |
| `abort()` in native code | **No** | Yes | Yes |
| `kill -SEGV` from outside | **No** | Yes | **No**, it keeps running |

- The report takes about 2 s, in two steps. First the game starts `createdump`, in its own process
  group, so `SIGTERM` to the group would hit it too. Then the game ends, and
  `Waylith.CrashHandler` writes the zip **in a session and process group of its own**.
- Both inherit the profile's lock file. Once the lock is free, the zip is complete.
- To notice a native crash, look for those two processes or for a new zip, not only at the log.
- After the dump, `/proc/<pid>/environ` and `/proc/<pid>/fd` of the game belong to root.

## Load times

Seconds since the log's `Started:` line, read from the log's own timestamps. Exit is wall
clock from launch. No other game ran during these runs. All ran with all five expansions and
the probe as the only mod, used `-NoWindow` unless stated,
exited with code 0, wrote `Log closed.` and logged 0 errors.

| Run | Defs loaded | Menu | New game | Map ready | Exited |
|---|---|---|---|---|---|
| Fresh profile 1 | 9.3 | 16.2 | 19.9 | 23.2 | 24.6 |
| Fresh profile 2 | 7.0 | 14.9 | 18.7 | 21.4 | 22.6 |
| Fresh profile 3 | 6.8 | 14.9 | 18.7 | 23.9 | 24.6 |
| Warm profile 1 | 6.8 | 7.5 | 11.5 | 16.3 | 17.6 |
| Warm profile 2 | 6.7 | 7.4 | 11.6 | 15.2 | 16.6 |
| Warm profile 3 | 6.8 | 7.5 | 11.7 | 16.4 | 17.6 |
| `-Headless`, warm | 6.1 | 6.9 | 11.1 | 16.2 | 19.3 |
| Normal window, warm | 9.3 | 9.9 | 14.6 | 20.0 | 20.6 |
| Software Vulkan, fresh | | | | 27.2 | |
| Software Vulkan, warm | | | | 17.4 | |
| Steam closed, warm | 8.6 | 9.3 | 13.4 | 17.5 | 18.6 |

- **A warm profile saves about 7 s, all of it before the menu.** The profile holds the game's
  own caches: after one run it was 28 MB, of which `TextureCache` was 27 MB and `ShaderCache`
  0.9 MB. Reuse one profile per test setup rather than starting fresh.
- The GPU drivers' own shader caches stay in `~/.cache` (`nvidia`, `mesa_shader_cache`), which
  `XDG_CONFIG_HOME` does not move and `--fresh` does not clear. A first run on a new machine
  may be slower than the fresh runs here.
- **A `-Headless` run empties the profile's texture cache.** The next run with graphics
  reached the menu in 13.5 s instead of 7.5 s. Keep separate profiles for headless and
  graphics runs; the prototype warns when a profile switches.
- `-Headless` is not reliably faster than a warm `-NoWindow` run: three headless runs took
  13.5, 14.8 (the run with no Vulkan driver) and 16.2 s to the map.
- Without the expansions (Core and the probe only), an earlier round measured 21.3 s, right
  after a mod-list change emptied part of the cache; it was not repeated on a settled profile.
  Expansions are not the main cost: defs load in about 7 s either way.

## Running without a GPU

Software Vulkan used Mesa's lavapipe driver from Arch's `vulkan-swrast` package, at the same
version as the installed Mesa (26.3.2), extracted into a temporary folder without installing
it. Its `lvp_icd.x86_64.json` was copied and its `library_path` set to the extracted
`libvulkan_lvp.so`, then the launcher ran with only that driver visible:

```
VK_DRIVER_FILES=<dir>/lvp_icd.x86_64.json VK_ICD_FILENAMES=<dir>/lvp_icd.x86_64.json \
  research/launch/rwlaunch.py --window hidden
```

The log selected `llvmpipe (LLVM 23.1.5, 256 bits)`. Its only Vulkan warning, apart from layer
messages, was `GpuProbe: incomplete after 2029 ms`, after which the game used its lowest
graphics tier.

The run with no Vulkan driver hid every driver the same way, with
`VK_DRIVER_FILES=/nonexistent.json`, and used `--window headless`.
- An earlier round, timed by polling instead of log timestamps and partly overlapping other
  games, gave the same picture (warm 16–18 s, fresh about 25 s).

## Debugging

Tested with [netcoredbg](https://github.com/Samsung/netcoredbg) 3.2.0, run from a downloaded
release without installing it. The machine had `kernel.yama.ptrace_scope = 1`, the common
default, and no root was used.

- **Attach to a running game:** `netcoredbg --interpreter=cli --attach <pid>` listed 38 threads
  and a full main-thread stack, from the game's `Main` through the play loop's `Update` down to
  the tick. Continue, interrupt and detach all worked, and the game kept running afterwards.
- **Breakpoints in a mod:** build the mod with symbols (`-p:DebugType=portable`), then start
  the game under the debugger
  (`netcoredbg --interpreter=cli -- <game>/RimWorld -quicktest -NoWindow`, with
  `XDG_CONFIG_HOME` set). A breakpoint in `Probe.cs` showed as pending until the mod loaded,
  then hit 13.8 s after `run`; `print map.Size.x` returned `250`.
- **Quit carefully.** `quit` while the game was stopped at a breakpoint ended the game. `quit`
  while it was running hung; force-killing the debugger then left the game ignoring `SIGTERM`
  until it was killed with `SIGKILL`. Interrupt first, then quit.
- **This repository's commits use SHA-256 ids, which .NET's SourceLink rejects** (`…is not a
  valid commit hash`) whenever a project builds with symbols. The probe sets
  `EnableSourceLink=false`. ENG-1009 found that this is not always enough: the SDK's git query
  can fail first (`Unsupported repository extension 'objectformat'`). Subcore's projects set
  `EnableSourceControlManagerQueries=false` instead, which avoids both errors.
- The 1.7 modding notes say Rider can launch or attach to the game too. Not tested here.

## Consequences for Subcore

- **`subcore launch` ([ENG-939](https://linear.app/nmajestic/issue/ENG-939))**: port
  `rwlaunch.py`. Direct launch; `XDG_CONFIG_HOME` profile with a lock and an ownership marker;
  `-quicktest`; owned expansions in release order; pid-checked log with an open handle; times
  from log timestamps; fail-fast lines; separate profiles for headless and graphics runs.
- **`subcore stop` ([ENG-941](https://linear.app/nmajestic/issue/ENG-941))**: `SIGTERM` the
  process group, wait, then `SIGKILL` and report it. After a crash, wait for the crash report
  instead of signalling.
- **Mod list ([ENG-936](https://linear.app/nmajestic/issue/ENG-936), [ENG-937](https://linear.app/nmajestic/issue/ENG-937))**:
  write `ModsConfig.xml` into the profile on every run, expansions in release order. `-mod=`
  only as an option for local-only lists.
- **Readiness**: the probe's markers until Subcore Link exists; then Link's handshake replaces
  them ([ENG-973](https://linear.app/nmajestic/issue/ENG-973)).
- **Parallel runs**: one profile each, and unique folder names for anything deployed to
  `<game>/Mods`.
- **Debugging**: netcoredbg works for agents without root. Any Subcore build with symbols must
  disable SourceLink while the repo uses SHA-256 commit ids.
- **Clean-machine tests ([ENG-1001](https://linear.app/nmajestic/issue/ENG-1001))**:
  `-Headless` needs no Vulkan driver; software Vulkan (lavapipe) is enough for graphics runs.
  Try a real VM there.

## Not tested

- A real VM.
- Whether the picture rendered under software Vulkan is correct.
- Workshop mods on disk with Steam closed (expected not to load).
- Launching through Steam with test arguments (`steam -applaunch`).
- A real game crash through the prototype (its crash path was checked against a fake game only).
  ENG-941 tested [real crashes](#real-crashes) later.
- The flags marked "No" in the [flag table](#flags).
