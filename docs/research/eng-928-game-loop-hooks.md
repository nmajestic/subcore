# ENG-928: How a mod hooks into the game loop under Waylith

Linear: [ENG-928](https://linear.app/nmajestic/issue/ENG-928/find-how-a-mod-hooks-into-the-game-loop-under-waylith) · Milestone v0.1.0

Checked on 2026-12-14 against a Steam install of RimWorld `1.7.5028 rev893` on Arch Linux x64
(.NET `10.0.15-waylithclr.dev`, Vulkan on an NVIDIA GPU, Wayland session). Every result below
was observed in the running game with a throwaway test mod. The test mod is not in this
repository, and no game code is quoted here.

This decides how Subcore Link ([ENG-972](https://linear.app/nmajestic/issue/ENG-972)) is built.

## Answer

| Question | Answer |
|---|---|
| Do the usual entry points still work? | **Yes, all of them.** `Mod` subclass, `[StaticConstructorOnStartup]`, `GameComponent`, `MapComponent`, and a plain `MonoBehaviour` on a `DontDestroyOnLoad` `GameObject`. **But** the `Mod` constructor and the component constructors and `FinalizeInit` now run on **worker threads**, not the main thread. |
| How do we run code on the main thread from a background thread? | **A `MonoBehaviour` created in the `Mod` constructor, draining a `ConcurrentQueue` in `Update()`.** It runs every frame from the frame after mods load, through loading screens, map generation, the main menu and play. Waylith's `MainThreadSynchronizationContext` also works, if it is captured on the main thread. `LongEventHandler.ExecuteWhenFinished` is **not** a dispatcher. |
| Can a mod open a Unix domain socket on Linux? | **Yes.** `System.Net.Sockets` with `UnixDomainSocketEndPoint` works in-game, with `0600` permissions. A command round trip takes about 8 ms (p50) and 11 ms (p95). |
| Can we capture a screenshot or render a def or UI window to an image? | **Yes, three ways verified.** `ScreenCapture.CaptureScreenshot(path)` writes the full frame with UI. A def's icon or graphic texture renders to PNG through a `RenderTexture` blit. A UI window is a screenshot cropped to `windowRect × Prefs.UIScale`, which was pixel exact. `ScreenCapture.CaptureScreenshotAsTexture()` returns an **all-white** image and must not be used. |
| Caveats that shape Link | **The game loop freezes while its window is not visible** (Wayland and X11, tested on niri), so the pump stops too. **Overwriting a loaded mod DLL in place breaks the running game.** See [Hazards](#hazard-the-game-loop-freezes-when-its-window-is-not-visible). |
| Done criterion | **Met.** The test mod received commands over a Unix socket and ran them on the main thread (`thread=1`, `UnityData.IsInMainThread == true`), then returned the result over the socket. |

## How it was tested

The test mod was a `net10.0` class library referencing `Assembly-CSharp`, `UnityStubs` and
`Waylith` from the install (see [ENG-925](eng-925-assemblies-and-decompiling.md) for the build
setup). It had no Harmony dependency and ran with only Core active. It logged the managed
thread id, `UnityData.IsInMainThread`, `Time.frameCount` and `SynchronizationContext.Current`
from every hook, and served a line-based text protocol on a Unix socket.

The game was launched straight from the install, outside Steam's launcher (the Steam client
was running):

```sh
./RimWorld -savedatafolder=<private dir> -quicktest
```

`-savedatafolder` gave the run its own `Config/ModsConfig.xml`, so the user's mod list, prefs and
saves were never touched. `-quicktest` generates a small colony map and goes straight into play.
About a dozen runs were made. Commands were sent with `socat` and a short Python client.

## Entry points

Frame numbers are from one representative run. Thread 1 is the main thread.

| Hook | Runs? | Thread | When |
|---|---|---|---|
| `Mod` subclass constructor | Yes | **Worker** (not main), `SynchronizationContext.Current == null` | Frame ~15, about 2.5 s after launch, while mod assemblies load |
| `MonoBehaviour.Awake` (from `AddComponent` in the `Mod` ctor) | Yes | Same worker thread, inside `AddComponent` | Immediately |
| `MonoBehaviour.Start`, `Update`, `LateUpdate`, `OnGUI` | Yes | Main | From the next frame on, every frame, for the life of the process (while the window is visible) |
| `[StaticConstructorOnStartup]` | Yes | Main | Frame ~160, after defs load |
| `GameComponent` ctor, `FinalizeInit` | Yes | **Worker** (long-event thread) | On new game or load |
| `MapComponent` ctor, `FinalizeInit` | Yes | **Worker** (long-event thread) | During map generation |
| `GameComponentTick`, `GameComponentUpdate`, `GameComponentOnGUI` | Yes | Main | Once the game is playing |
| `MapComponentTick`, `MapComponentUpdate` | Yes | Main | Once the game is playing |
| `MonoBehaviour.OnApplicationQuit`, `OnDestroy` | **No** | | Never fired on a clean quit |
| `UnityEngine.Application.quitting` | Yes | Main | On a clean quit (`Root.Shutdown()`) |
| `AppDomain.CurrentDomain.ProcessExit` | Yes | Worker | On a clean quit, after `Application.quitting` |

What this means:

- **Never touch game or engine state in a `Mod` constructor, a component constructor or
  `FinalizeInit` without checking the thread.** Do not assume they run on the main thread. Creating a `GameObject` and adding a component from the `Mod` constructor did
  work, but that is the only engine call tested there.
- `GameComponent` and `MapComponent` exist only while a game is loaded. They cannot serve the
  main menu, loading screens or a game that has not started yet.
- `UnityData.IsInMainThread` is correct under Waylith and is the check to use.

## Running code on the main thread

| Approach | Result |
|---|---|
| `MonoBehaviour.Update()` drains a `ConcurrentQueue<Action>` | **Works in every state tested** (while the window is visible). Recommended. |
| `SynchronizationContext.Current` captured in `MonoBehaviour.Start()` (a `Waylith.MainThreadSynchronizationContext`), then `Post` from the socket thread | **Works.** The callback ran on thread 1 within the same frame. |
| `SynchronizationContext.Current` captured in the `Mod` constructor | **Fails.** It is `null` there, because the constructor runs on a worker thread. |
| `LongEventHandler.ExecuteWhenFinished(action)` from a background thread | **Wrong thread.** With no long event running, it ran the action **immediately on the calling socket thread**. It is not a dispatcher. |
| `GameComponentUpdate` / `MapComponentUpdate` | Main thread, but only while a game is loaded. |

**Availability during startup.** A client polled the socket every 0.2 s from launch until the map
was playable (15 s in total). The socket was listening about 2.5 s after launch. Every request was
answered on the main thread through the whole sequence: the entry screen, def loading, the main
menu state, map generation and play. Three requests waited longer than 100 ms (about 2.1 s, 1 s
and 0.2 s). They were most likely moments when the main thread itself was blocked by loading work, so Link
clients need a generous timeout during startup (30 s is safe) rather than treating a slow answer
as a dead game.

**Latency.** 50 sequential `ping` commands on one connection, in play:
min 0.9 ms, p50 8.2 ms, p95 11.1 ms, max 18.4 ms. That is up to one frame of queueing plus the
round trip, as expected for a per-frame pump.

## Unix domain socket

Works with no special setup:

```csharp
var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
socket.Bind(new UnixDomainSocketEndPoint(path));
File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
socket.Listen(4);
```

Findings that Link must design for:

1. **Stale socket files.** If the game is killed, the socket file stays behind. Delete it before
   `Bind`. On a clean quit, `AppDomain.ProcessExit` (or `Application.quitting`) can delete it:
   both fired and the file was gone. `OnApplicationQuit` did not fire, so it cannot be used.
2. **More than one game can run at once.** During this spike, other test runs launched their own
   game instances on the same machine. A fixed socket path would collide. Put the PID in the path,
   for example `$XDG_RUNTIME_DIR/subcore/link-<pid>.sock`, and let the CLI pick the instance it
   launched. *Later decision:* the CLI chooses the full path per launch and passes it in
   `SUBCORE_LINK_SOCKET` ([findings](../findings/v0.1.0.md#8-socket-path)).
3. **An unhandled exception on a background thread kills the game.** It is a normal .NET process.
   The socket thread must catch everything, and so must every handler.
4. Use `$XDG_RUNTIME_DIR` (it was `/run/user/1000`) and fall back to `/tmp` if it is unset.

## Screenshots and rendering to images

| Method | Result |
|---|---|
| `ScreenCapture.CaptureScreenshot(path)` on the main thread | **Works.** A 1920×1080 PNG of the full frame including UI, written shortly after the call (asynchronously). |
| `ScreenCapture.CaptureScreenshotAsTexture()` from `Update` | **Broken.** Returns a full-size texture that is **solid white**. |
| Def icon: `ThingDef.uiIcon` → `RenderTexture.GetTemporary` + `Graphics.Blit` + `Texture2D.ReadPixels` + `EncodeToPNG` | **Works.** 128×128 RGBA PNGs for `MealSimple` and `Gun_Revolver`, correct content. |
| Def graphic: `ThingDef.graphic.MatSingle.mainTexture` through the same blit | **Works.** `Gun_Revolver` 128×128, `Steel` 64×64. |
| UI window: open the window, wait at least one frame, `CaptureScreenshot`, crop to `windowRect` scaled by `Prefs.UIScale` | **Works, pixel exact.** At UI scale 1.2, a 640×460 dialog at (480, 220) is the 768×552 pixel rect at (576, 264), measured from the top left. |

So Link can return images without any new rendering code: a screenshot for the whole screen or
any window, and a blit for def textures. Cropping is best done after the PNG is written, outside
the main thread, because `CaptureScreenshot` writes the file later. Rendering a def as it looks
in the world (rotations, stuff color, overlays) or a window offscreen was not tried. Waylith has
internal capture passes (`RimWorldWaylith.Rendering.ScreenCaptureFeature` and
`CameraCaptureFeature`) that may help if [ENG-979](https://linear.app/nmajestic/issue/ENG-979)
needs that; they are not public API.

## Hazard: the game loop freezes when its window is not visible

The desktop used for testing runs **niri**, a scrolling Wayland compositor. When a new game
window opened while another window had focus, it was placed off-screen. In that state:

- The main thread sat in `poll` with **0 CPU ticks over 5 s**, and `Time.frameCount` stopped.
  Loading stopped part way, the map never finished, and every request on the socket timed out.
- As soon as the window was made visible (floated onto the screen with
  `niri msg action toggle-window-floating`), the main thread resumed, loading finished and the
  queued requests were answered.
- The same freeze happened with `WAYLITH_BACKEND=x11` (the game running through XWayland).
- `WAYLITH_BACKEND=headless` does not work for the game: it never got past Vulkan setup, with
  the main thread spinning at 100% CPU.

The likely cause is that presenting a frame blocks until the compositor says the window can draw
again, and compositors stop doing that for hidden windows. Other compositors may behave
differently when a window is minimized or on another workspace, but Subcore cannot rely on it.

What this means for Subcore:

1. **`subcore launch` (v0.3.0) must make sure the game window is visible**, or every later step
   stalls. On niri the window's Wayland `app_id` is `rimworld` (`ludeon.rimworld` under X11), which
   the launcher can use to find and show it.
2. **Link must report a stalled pump instead of hanging.** The socket thread records the frame
   number and time of the last `Update()`. If a request waits more than a few seconds and the
   frame has not moved, Link returns an error such as "the game's main loop is paused, likely
   because its window is not visible".
3. **Unattended runs** (CI, scenario tests in v0.8.0, parallel agents) need a game that never
   has a hidden window. A nested compositor (`gamescope`, `weston`) was considered here but not
   tested. [ENG-927](eng-927-launch.md) later found that the `-NoWindow` flag (no window, GPU
   rendering) and the `-Headless` flag (no graphics device) both keep the loop running to a live
   map, so unattended runs use `-NoWindow`. Whether screenshots work under `-NoWindow` is still
   open ([findings](../findings/v0.1.0.md#3-unattended-runs-and-the-window-visibility-freeze)).

## Hazard: overwriting a loaded mod DLL breaks the running game

This first showed up by accident, when a parallel test overwrote the test mod's DLL while the
game had it loaded, and the game crashed about 30 s later. It was then reproduced on purpose
with a second build of the same mod:

| How the DLL was replaced while the game ran | Result |
|---|---|
| In place (`cp new.dll Mod.dll`) | **Broken.** Methods that had already been compiled kept working. The first call into any method that had not been compiled yet threw `System.BadImageFormatException` ("The signature is incorrect"). On the main thread that was a caught error, but the mod stayed broken until restart, and even its own quit handler failed. On a background thread it was unhandled and **killed the game** (`SIGSEGV`, crash dump). |
| Atomic replace (`cp new.dll .tmp.dll && mv .tmp.dll Mod.dll`) | **Safe.** The game kept running the old code (new commands still returned the old strings), with no errors. The new build takes effect on the next launch. |

Rules for Subcore:

- `subcore deploy` (v0.2.0) must write each file to a temporary name in the same folder and
  `rename` it into place, never overwrite it. This also covers `deploy --watch`.
- [ENG-930](https://linear.app/nmajestic/issue/ENG-930) (hot reload) must treat a loaded
  assembly's file as immutable.
- Parallel agents or tests must each use their own mod folder, `packageId`, socket path and
  save-data folder.

## Launch notes for v0.3.0

> **Superseded by [ENG-927](eng-927-launch.md) and the [v0.1.0 findings](../findings/v0.1.0.md).**
> `-savedatafolder` moves only `Config/` and `Saves/`: logs and crash reports stay in the
> player's real config folder, so test runs isolate with `XDG_CONFIG_HOME` instead.
> The notes below are kept as observed during this spike.

- Running the `RimWorld` binary directly works while the Steam client is running. No launcher is
  needed.
- `-savedatafolder=<dir>` moves config, saves and caches into `<dir>`, which makes isolated test
  runs easy.
- `-quicktest` loaded a playable map about 15 s after launch.
- Crash dumps are **not** moved by `-savedatafolder`. They still go to
  `~/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/Crashes/`, because that path is set
  in `RimWorld.runtimeconfig.json`. A crash zip from this spike is still there.
- Log timestamps are local time.
- `WAYLITH_BACKEND` selects the windowing backend (`wayland` by default on a Wayland session,
  `x11` works through XWayland, `headless` does not boot the game).

## Decision for Subcore Link

1. The `Mod` subclass constructor creates a `GameObject`, marks it `DontDestroyOnLoad`, adds a
   `LinkBehaviour : MonoBehaviour`, and starts the socket thread. Nothing else runs there.
2. The socket thread reads JSON-RPC requests and puts each one on a `ConcurrentQueue` with a
   `TaskCompletionSource`. It never touches game state.
3. `LinkBehaviour.Update()` drains the queue on the main thread with a per-frame time budget, and
   completes each request. Everything is caught and returned as a JSON-RPC error.
4. No Harmony patch is needed for the pump, and none was used in this test. Link does not depend
   on the Harmony mod to reach the main thread.
5. Socket under `$XDG_RUNTIME_DIR/subcore/`, at the path the CLI passes in `SUBCORE_LINK_SOCKET`
   ([findings](../findings/v0.1.0.md#8-socket-path)), mode `0600`, stale file removed before
   bind, removed again on `AppDomain.ProcessExit`.
6. The socket thread tracks the last `Update()` frame and time, and fails slow requests with a
   clear "main loop paused" error instead of hanging (see the window visibility hazard).
7. Requests that need a loaded game (`Current.ProgramState == Playing`) check for it and return a
   clear error otherwise, because the pump also runs on the menu and loading screens.
8. Images: `CaptureScreenshot` plus a crop for screens and windows; a `RenderTexture` blit for def
   textures. Never `CaptureScreenshotAsTexture`.

## Open questions for later issues

- Whether patches on `UnityStubs` or `Waylith` methods can miss inlined call sites (raised in
  ENG-925) is a Harmony question. It was not tested here because the pump needs no patch.
  ENG-929 could not answer it without running the game, so it now belongs to
  [ENG-968](https://linear.app/nmajestic/issue/ENG-968).
- ~~Whether a nested headless compositor (`gamescope`, `weston`) lets the game run with no visible
  window.~~ Answered differently by ENG-927: `-NoWindow` runs the loop with no window at all.
  Whether screenshots work under `-NoWindow` is now ENG-979's question.
- Whether keyboard focus alone matters, separate from visibility. In every run where the window
  was visible, the loop ran.
