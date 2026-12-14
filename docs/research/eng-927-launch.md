# ENG-927: Launching RimWorld 1.7 from the command line

Linear: [ENG-927](https://linear.app/nmajestic/issue/ENG-927/figure-out-how-to-launch-the-game-from-the-command-line) · Milestone v0.1.0

Checked on 2026-12-14 against a native Linux Steam install of RimWorld `1.7.5028 rev893`
(Waylith engine, Vulkan) with all five expansions, on Arch Linux with an NVIDIA RTX 2050 and an
AMD Radeon 660M. Every launch used Subcore's own probe mod (`subcore.launchprobe`, source in
[`research/launch/launchprobe/`](../../research/launch/launchprobe/)). No published mod was used.
Flags were found by listing the strings in the shipped assemblies; no game code was decompiled
for this issue and none is quoted.

`<game>` is the game folder. `<ROOT>` is
`${XDG_CONFIG_HOME:-$HOME/.config}/unity3d/Ludeon Studios/RimWorld by Ludeon Studios`
(see [ENG-926](eng-926-logs-and-config.md)).

## Answer

**One command does it.** [`research/launch/rwlaunch.py`](../../research/launch/rwlaunch.py)
launches the game with a chosen mod list in an isolated profile, waits for the test map, then
closes the game. Pass the mods under test with `--mods <id>,<id>`:

```
$ research/launch/rwlaunch.py            # warm profile, probe only
game     ~/.local/share/Steam/steamapps/common/RimWorld (1.7.5028 rev893)
mods     ludeon.rimworld, ludeon.rimworld.royalty, …, ludeon.rimworld.odyssey, subcore.launchprobe
argv     -quicktest
defs     8.3s   new-game 13.3s   map-ready 16.3s   exit 16.6s
stop     sigterm   exit-code 0   log-closed yes   errors 0
result   ok
```

| Question | Answer |
|---|---|
| Direct launch or through Steam? | **Directly**: run `<game>/RimWorld`, a native .NET host. It works with Steam running, and `<game>/steam_appid.txt` lets Steamworks start without Steam launching the game. Launching directly gives Subcore the real process id, its own environment and its own arguments. |
| Does it work without Steam running? | **Probably yes, not proven.** With Steam unreachable (simulated by an empty `HOME`), the game logged two `SteamAPI.Init() failed` warnings and reached the map normally. A run with the Steam client fully closed was not done, because Steam was in use on the test machine. |
| Quick test map | **`-quicktest`** goes straight to a small generated colony map. Dev mode is **not** required for it. |
| Dev mode | `<devMode>True</devMode>` in `<ROOT>/Config/Prefs.xml`. There is no flag for it. |
| Isolating a test run | **Set `XDG_CONFIG_HOME` to a per-run folder.** That moves config, mod list, saves, logs and crashes together. `-savedatafolder=` moves config and saves but **not** the log, so two runs would share one `Player.log` ([ENG-926](eng-926-logs-and-config.md)). |
| Setting the mod list | **Write `ModsConfig.xml` into the isolated profile.** `-mod=` also works, but only for mods in `<game>/Mods`; it silently drops Workshop mods such as Harmony. Expansions must be listed in **release order**, or `-quicktest` crashes. |
| Minimised, hidden, headless | `-NoWindow` hides the window but still renders on the GPU. `-Headless` starts no graphics device at all and is the fastest. There is no minimise or no-focus flag; `-NoWindow` covers that need. |
| Knowing when loading has finished | **The game logs nothing when the map is ready.** The probe mod writes `[SubcoreLaunchProbe] map-ready` on the first frame the map is on screen. |
| Clean shutdown | **`SIGTERM` closes the game cleanly**: exit code 0 and `Log closed.` within 0.4 s (2 s headless). The probe can also quit through the game's own shutdown (0.24 s). Fall back to `SIGKILL` on the process group. |
| Typical load time | **16–18 s** to a live map with a warm profile, **about 25 s** with a fresh one, **14 s** headless. |
| VM / software Vulkan (lavapipe) | **Not tested**: no software Vulkan driver is installed on the test machine. `-Headless` needs no GPU, which makes it the best candidate for clean-machine runs. |
| New in 1.7 | `-mod=`, `-Headless`, `-NoWindow`, boot diagnostics (`-QuitAfterBoot` and others), Vulkan selection and fallback flags, and direct debugger attach (Doorstop is gone). See [Flags](#flags). |

## How the prototype works

1. Find the game through the Steam libraries (as in [ENG-924](eng-924-install-and-mod-layout.md)).
2. Read every expansion's `About.xml` and sort them by `steamAppId`, which gives release order.
3. Create or reuse the profile folder and take an exclusive lock on it, which the game process
   inherits so the profile stays locked while the game runs.
4. Write `<profile>/unity3d/…/Config/ModsConfig.xml` (Harmony if asked for, Core, the
   expansions, the requested mods, the probe) and set `devMode` and `runInBackground` in
   `Prefs.xml`, keeping any other prefs from earlier runs.
5. Start `<game>/RimWorld -quicktest` with `XDG_CONFIG_HOME=<profile>`, in its own process
   group.
6. Follow `<profile>/…/Logs/Player.log`. The file is opened only when its header names the
   game's pid, and the handle stays open.
7. Stop when the probe reports the map, when a fatal line appears, when the game exits, or at
   the timeout. Then send `SIGTERM` to the process group, and `SIGKILL` after a grace period.

Its options cover every variant measured below: `--window hidden|headless`,
`--mod-list flag` (use `-mod=`), `--stop probe`, `--no-quicktest` (stop at the main menu),
`--keep-open`, `--fresh` and `--no-dlc`. Run it with `--help` for the full list.

The probe is built with the .NET SDK against the local install and copied into
`<game>/Mods/SubcoreLaunchProbe`. Neither the game's DLLs nor the built probe are committed.

```
dotnet build -c Release research/launch/launchprobe/Source -p:RimWorldDir=<game>
research/launch/rwlaunch.py --install-probe
```

## Launching

### Direct launch

`<game>/RimWorld` is a native host for the game's own .NET 10 runtime
(`10.0.15-waylithclr.dev`, `libcoreclr.so` loaded from `<game>`). The log header records it as
`Command: <game>/RimWorld.dll …`. Run it with `<game>` as the working directory.

- The game's `Readme.txt` and `Notes for Linux Users.txt` mention start scripts that do not
  exist in 1.7. Ignore them.
- `--help` and `-h` print nothing and just start the game. There is no usage text.
- Steam's launch path (`steam -applaunch 294100 <args>`) was not tested. It would make the
  process a child of Steam, so Subcore would lose the pid and its environment. Do not use it.

### Steam

Steam was running during every test. `steam_appid.txt` (`294100`) is in `<game>`, which is
what Steamworks needs to start outside a Steam launch. With Steam unreachable, the game logged
these two warnings and carried on to a normal map:

```
[Steamworks.NET] SteamAPI.Init() failed. Possible causes: Steam client not running, …
```

Expect Workshop features to be unavailable in that case. Workshop mods on disk still load
through `ModsConfig.xml`, because they are read from the Steam library folder.

### Several games at once

Two games ran side by side with different profiles, and both reached the map and closed
cleanly. Two things are still shared:

- `<game>/Mods`. Two runs that deploy a mod with the same folder name overwrite each other's
  files. This happened during this research: another research probe used the same folder
  name and package id, so this probe was renamed to `subcore.launchprobe`.
- The GPU. Times overlap badly when two games generate maps at once.

## Flags

**Tested** means a run on the test build confirmed the behaviour. The rest are present in the
shipped assemblies on this build; their behaviour is taken from the
[1.7 modding notes](https://rimworldwiki.com/wiki/Modding_Tutorials/RimWorld_1.7_Mod_Updates),
a public 1.7 launch-argument reference, or the flag's name, and was not checked here.

Engine flags ignore case and a leading `-` or `+`. Game flags with a value need exactly one
`=`.

| Flag | What it does | Tested |
|---|---|---|
| `-quicktest` | Skip the menu and start a small generated colony map. Dev mode not needed. | Yes |
| `-mod=<id>;<id>` | Run with this mod list instead of `ModsConfig.xml`. Comma or semicolon separated. Core and all installed expansions are added. Logs `Running with command line mod list: …`. `ModsConfig.xml` is left byte-for-byte unchanged. Only mods in `<game>/Mods` are accepted; others log `-mod: '<id>' is not in the local Mods folder, ignoring`. | Yes |
| `-savedatafolder=<path>` | Moves `Config/` and `Saves/` only. Not enough for isolation ([ENG-926](eng-926-logs-and-config.md)). | Yes |
| `-NoWindow` | Creates the window and graphics device but never shows the window. Renders normally. | Yes |
| `-Headless` | No graphics device and no window. No GPU lines in the log. Logged one `UnityStubs` "Stub!" warning for a drawing call, so do not use it for anything visual. | Yes |
| `-QuitAfterBoot`, `-ScreenshotAfterBoot`, `-MemoryReportAfterBoot` | Act after a fixed number of engine updates during boot, not after the map. Not useful for "map ready". | `-QuitAfterBoot` in ENG-926 |
| `-NoCrashDialog` | No crash dialog, for unattended runs. | In ENG-926 |
| `-WindowSize=<w>,<h>`, `-WindowPos=<x>,<y>` | Initial window size and position. | No |
| `-Verbose`, `-NoFileLog`, `-NoFileLogCallstacks` | Log detail and whether `Player.log` is written. | No |
| `-NoSteamOverlayInput` | Skip the Steam overlay input hook. | No |
| `-gpu` | Appears to pick a GPU when several are present (the engine has preferred-GPU name and uuid settings, and the log lists each GPU with its uuid). Value syntax unknown. | No |
| `-ResetVulkanFallback`, `-NoVulkanFallback`, `-NoVulkanLayers`, `-EnableVulkanValidation`, `-EnableGpuAssistedValidation` | Vulkan startup control and validation. See [Vulkan fallback](#vulkan-fallback). | No |
| `-AssetPack <path>`, `-NoAssetPack`, `-BakeModAssetPacks` | Asset pack overrides. `-AssetPack` takes its value as the next argument, not with `=`. | No |
| `-WaitForExitingPid=<pid>` | Wait for an earlier game process to exit before starting. | No |
| `-logfile` | Ignored ([ENG-926](eng-926-logs-and-config.md)). | Yes |

`-quicktest`, `-mod=` and `-savedatafolder=` are read by the game. The rest are read by the
Waylith engine or its host.

### Vulkan fallback

When a launch fails during Vulkan startup, the engine moves to a more conservative "fallback
stage" for the next launch and remembers it in `<ROOT>/VulkanFallbackStage.txt`. The test
machine's own profile was at stage 3, which disables implicit Vulkan layers (Steam overlay,
capture tools):

```
WARN [VulkanStartup] Vulkan fallback stage 3: a previous launch only booted at this stage, -ResetVulkanFallback clears it.
```

Because the file lives under `<ROOT>`, a fresh isolated profile starts again at stage 0.
If test runs crash in Vulkan startup when the player's normal launches do not, this is the
first thing to compare.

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

- Use **package ids**, lowercased. Workshop and local mods both work.
- List every installed expansion under `knownExpansions`, or the game shows a "new expansion"
  dialog.
- **Expansions must be in release order.** With Odyssey listed before Royalty (alphabetical
  order), defs came out wrong and `-quicktest` threw a `NullReferenceException` while
  generating the starting reading policies. In release order: 0 errors. Sort by the
  `steamAppId` in each expansion's `About.xml` rather than hard-coding names.
- Harmony goes first. Full sorting by each mod's `loadBefore`/`loadAfter` is
  [ENG-937](https://linear.app/nmajestic/issue/ENG-937).
- Because the profile is isolated, writing this file never touches the player's own mod list.
  A failed load can make the game **rewrite** the file with a reset list
  ([ENG-926](eng-926-logs-and-config.md)), so write it fresh before every run.

### `-mod=`

`-mod=` is simpler for a list made only of local mods, and it never writes `ModsConfig.xml`.
It does not replace the config file for Subcore, for two reasons:

- It drops Workshop mods, and Harmony is normally a Workshop mod. A test run that needs
  Harmony from the Workshop cannot use `-mod=`.
- It always adds every installed expansion, so it cannot test a mod without an expansion.

Subcore already writes an isolated profile, so the config file costs nothing extra. Keep
`-mod=` as an option for local-only lists.

## Knowing when the game is ready

There is no vanilla line for "map ready". After `Initializing new game with mods:` and the mod
list, a clean quicktest run logged nothing more until shutdown. `-QuitAfterBoot` and its
siblings count engine updates during boot, so they cannot help either.

The probe mod adds two lines, and the launcher watches for game lines that mean the run cannot
succeed:

| Line | Meaning | Source |
|---|---|---|
| `[SubcoreLaunchProbe] defs-loaded` | All defs loaded, main menu next | Probe, static constructor run at startup |
| `Initializing new game with mods:` | Map generation started | Game |
| `[SubcoreLaunchProbe] map-ready size=WxH ticks=N` | First frame with the map on screen | Probe, first `MapComponentUpdate` |
| `Exception from asynchronous event` | A load step threw; the game stays open on an error screen | Game. **Fail fast.** |
| `Resetting mods config and trying again` | The mod list was rejected | Game. **Fail fast.** |
| `[Crash] === CRASH ===` | Fatal crash | Game. **Fail fast.** |

`MapComponentUpdate` runs every frame while a map is shown, paused or not, so its first call
is a reliable "the map exists and is drawn" signal. It needs no Harmony.

Subcore Link ([ENG-972](https://linear.app/nmajestic/issue/ENG-972)) will replace the probe
with a real readiness event over its socket. Until then, the launcher needs the probe
installed in `<game>/Mods`.

## Shutting down

| Method | Exit code | `Log closed.` | Time |
|---|---|---|---|
| `SIGTERM` to the process group | 0 | Yes | 0.3–0.4 s windowed, up to about 2 s headless |
| Probe calls the game's own shutdown (`--stop probe`) | 0 | Yes | 0.24 s after map-ready |
| `SIGKILL` | killed | No | Immediate. Last resort only. |

Both clean paths log many `[NativeAllocationRuntime] … was not freed before shutdown` warnings.
They are harmless; the log filter should drop them ([ENG-926](eng-926-logs-and-config.md)).

Use `SIGTERM` as the default for `subcore stop` ([ENG-941](https://linear.app/nmajestic/issue/ENG-941)),
with a short grace period before `SIGKILL`. Start the game in its own process group
(`setsid`) so the signal also reaches the crash handler and any helper processes.

## Load times

Seconds from start, as measured by the launcher. Log polling adds up to about 1 s. All runs
used the probe as the only mod besides Core and the expansions, exited with code 0, wrote
`Log closed.` and logged 0 errors.

| Run | Defs loaded | New game | Map ready | Exited |
|---|---|---|---|---|
| Fresh profile, `SIGTERM` | 8.3 | 20.3 | 27.3 | 27.6 |
| Fresh profile, probe quits | 8.3 | 19.3 | 24.3 | 24.5 |
| Fresh profile, `-mod=` | 9.3 | 21.3 | 25.3 | 25.6 |
| Fresh profile, `-NoWindow` | 9.3 | 20.3 | 25.3 | 25.7 |
| Fresh profile, `-Headless` | 6.5 | 12.3 | 14.3 | 16.3 |
| Reused profile, run 1 (after a headless run) | 11.3 | 24.3 | 32.3 | 32.7 |
| Reused profile, run 2 | 8.3 | 13.3 | 16.3 | 16.6 |
| Reused profile, run 3 | 8.3 | 13.3 | 18.3 | 18.6 |
| Reused profile, no expansions | 6.3 | 18.3 | 21.3 | 21.6 |

- **Warm profiles are about 8 s faster.** The shader and texture caches live under `<ROOT>`, so
  each profile has its own. Reuse one profile per test setup rather than starting fresh each
  time.
- Changing the mod list (the no-expansions run) costs some of the cache benefit on the next run.
- The first three fresh runs overlapped with other games on the same machine, so treat them as
  upper bounds.
- `-Headless` is fastest because nothing is drawn or uploaded to the GPU.

## Debugging

- The game runs on CoreCLR, and the install ships `libmscordbi.so` and `libmscordaccore.so`,
  the libraries a .NET debugger needs. The runtime's diagnostics socket and debugger pipes
  exist while the game runs.
- `DOTNET_*` environment variables are honoured: `DOTNET_EnableEventPipe=1` wrote a 7.1 MB
  trace.
- Doorstop is no longer used. The 1.7 modding notes say an IDE can launch the game or attach
  to it directly; Rider works, and Visual Studio needs
  `VSDebugger_ValidateDotnetDebugLibSignatures=0`.
- **Attaching a debugger was not tested here**: no debugger is installed on the test machine.
  Launching with `XDG_CONFIG_HOME` and the probe works the same under a debugger, because both
  are just environment and files.

## Consequences for Subcore

- **`subcore launch` ([ENG-939](https://linear.app/nmajestic/issue/ENG-939))**: port
  `rwlaunch.py`. Direct launch, `XDG_CONFIG_HOME` profile, `-quicktest`, release-ordered
  expansions, pid-checked log with an open handle, fail-fast lines, one lock per profile.
  Reuse profiles for speed.
- **`subcore stop` ([ENG-941](https://linear.app/nmajestic/issue/ENG-941))**: `SIGTERM` the
  process group, wait, then `SIGKILL`.
- **Mod list ([ENG-936](https://linear.app/nmajestic/issue/ENG-936), [ENG-937](https://linear.app/nmajestic/issue/ENG-937))**:
  write `ModsConfig.xml` into the profile every run. Release-order the expansions. `-mod=` only
  as an option for local-only lists.
- **Readiness**: the probe's two markers until Subcore Link exists; then Link's handshake
  replaces them ([ENG-973](https://linear.app/nmajestic/issue/ENG-973)).
- **Parallel runs**: one profile each, and unique folder names for anything deployed to
  `<game>/Mods`.
- **Clean-machine tests ([ENG-1001](https://linear.app/nmajestic/issue/ENG-1001))**: start with
  `-Headless`; try lavapipe for anything visual.

## Not tested

- A launch with the Steam client fully closed. A run with Steam unreachable was done instead.
- Software Vulkan (lavapipe) and running in a VM. No software driver is installed on the test
  machine, and none was installed for this.
- Attaching a debugger.
- Launching through `steam -applaunch`.
- The flags marked "No" in the [flag table](#flags).
