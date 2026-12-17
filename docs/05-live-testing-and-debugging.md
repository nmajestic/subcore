---
title: "Live testing and debugging"
description: "Launch isolated RimWorld test runs, hot-reload XML, textures, and C#, inspect live colony state, profile performance, capture screenshots, and replay player saves."
sidebar:
  order: 5
  label: Live testing and debugging
---

This guide covers everything you can do once RimWorld is running inside a Subcore test profile: launching cleanly, reading mod-grouped logs, hot-reloading XML, textures, and C#, driving the live colony through `Subcore.Link`, inspecting live objects and tracepoints, profiling TPS, capturing screenshots, and replaying bug-report `.rws` saves safely.

> **New here?** If you have not built and deployed a mod yet, start with [Build your first mod](04-your-first-mod.md). To let your AI assistant drive these commands for you, see [Working with AI assistants](03-working-with-ai-assistants.md).

## Clean test launches and readable logs

Every test run uses an isolated profile managed by Subcore, so your personal RimWorld saves, mod lists, and settings stay untouched (see [Configuration and safety](07-configuration-and-safety.md) to customize profiles).

### Build, deploy, and launch in one command

The quickest way to start a live test session from inside your mod folder is:

```bash
subcore deploy --launch
```

That builds your mod, runs its unit tests, deploys it into `Mods/`, restarts the test game with your mod enabled, waits for the test map to load, and prints a summary of any errors it finds.

If your mod is already deployed and you just want to start or restart the test game, use `subcore launch`:

```bash
subcore launch --window visible --restart
```

Common flags shared by `subcore deploy --launch` and `subcore launch`:

| Flag | What it does |
| --- | --- |
| `--profile <name>` | Select a named test profile from `config.json` (default: `default`). |
| `--no-map` | Stop at the main menu instead of loading a test map. Ideal when checking startup errors, XML loading, or main-menu UI. |
| `--window hidden\|virtual\|visible` | Pick the window mode: `hidden` (default, runs with `-NoWindow` out of your way), `virtual` (runs inside Xvfb on Linux so full-frame screenshots work without opening a desktop window), or `visible` (normal desktop window). |
| `--strict` | Fail the launch if a mod does not declare RimWorld 1.7 support. |
| `--restart` | On `subcore launch`, close any running test game before launching a fresh one. (`deploy --launch` restarts automatically.) |
| `--timeout <seconds>` | Set how long Subcore waits for RimWorld to finish loading (default: `180`). |

When you are finished testing, close the background test game cleanly:

```bash
subcore stop
```

### Read errors without scrolling through `Player.log`

Raw `Player.log` files bury the one exception you need under thousands of harmless engine and startup lines. `subcore log` parses the log from your latest test run, deduplicates repeated noise, and **groups errors and warnings by mod** so you can tell immediately whether an issue came from your mod, a dependency, or vanilla:

```bash
subcore log
```

Drill into specific details as needed:

```bash
# Show only problems attributed to one mod (by packageId or name)
subcore log --mod myname.coolmod

# Expand item #3 with its complete stack trace
subcore log --full 3

# Stream new errors live while the test game runs (exits when the game stops)
subcore log --follow

# Fetch only entries logged after a cursor from an earlier read
subcore log --since <cursor>
```

> **Tip:** `--since <cursor>` shines during multi-step debugging. Trigger an in-game action, then read only the brand-new log entries that action produced.

## Hot reload: edit XML, textures, and C# without restarting

Waiting for RimWorld to reboot after tweaking a stat, adjusting a sprite, or fixing an `if` branch kills momentum. Subcore pushes eligible edits straight into your running test game over `Subcore.Link`.

### Auto-reload as you save

Start a file watcher once and keep editing in your IDE:

```bash
subcore deploy --watch --hot
```

Whenever you save a file in your mod folder, Subcore detects what changed and pushes XML defs, textures, and eligible C# method edits directly into the running game with no manual rebuild or restart.

### One-shot smart hot reload

Prefer to push changes on demand (or let your AI assistant sync a single edit and verify it right away)? Run:

```bash
subcore deploy --hot
```

Subcore calculates what changed since the last sync and hot-reloads it. If you made a structural C# edit that .NET's Edit-and-Continue cannot apply in place (a "rude edit"), `subcore deploy --hot` automatically falls back to a clean build, deploy, and restart. Add `--no-restart` if you would rather be notified and decide for yourself:

```bash
subcore deploy --hot --no-restart
```

### Direct `Subcore.Link` reload commands

You can also invoke each reload step directly through `subcore link`, or check what the running game supports:

```bash
# Check runtime C# hot-reload capabilities and loaded assemblies
subcore link capabilities

# Hot-reload XML defs and textures (add --file <path>, --no-defs, or --no-textures to narrow it)
subcore link reload-xml

# Emit a Roslyn Edit-and-Continue C# delta and apply it to the running game
subcore link reload-csharp
```

### What reloads instantly vs. what needs a restart

| Change | Hot reload? | Why |
| --- | --- | --- |
| Editing XML def values (stats, recipes, costs, descriptions) | Instant | Subcore re-parses the changed XML and updates loaded defs in place. |
| Updating textures (`.png` sprites, icons, apparel) | Instant | Subcore reloads texture assets in memory without rebooting the game. |
| Editing C# method bodies (math, conditions, bug fixes, logging) | Instant | Roslyn emits an IL delta and applies it to the running .NET 10 runtime. |
| Adding new classes, structs, or enums | Needs restart | Structural type additions cannot be patched into an already-loaded assembly. |
| Adding, removing, or renaming fields/properties or changing method signatures | Needs restart | Existing live objects in memory already have fixed layouts. |
| Adding or rewiring Harmony patch attributes or hooks | Needs restart | Patch registration runs during mod startup and changes the call graph. |

In day-to-day modding, most balance tuning and bug fixing lives inside XML numbers, textures, and C# method bodies, turning one-minute restarts into one-second checks.

## Driving and inspecting the live colony (`subcore link`)

Once a test game is running, **`Subcore.Link`** gives you a direct bridge to RimWorld's main thread. Every `subcore link` command also accepts `--profile <name>` (for named test profiles) and `--json` (for scripting).

### Read live colony state

Confirm the game is responsive, then inspect whatever slice of the colony you are testing:

```bash
# Verify Link connectivity and main-thread responsiveness
subcore link ping

# High-level game and Link server status
subcore link status

# Quick snapshot: active map, colonists, wealth, and storyteller
subcore link overview

# List pawns (filter by colonists, prisoners, animals, hostiles, or all)
subcore link pawns --filter colonists
subcore link pawns --id <idOrName>

# Find things on the map by defName, ID, or area
subcore link things --def MealSimple --limit 20
subcore link things --x 120 --z 115 --radius 10

# Read a loaded Def or drill into one field/stat path
subcore link def Gun_AssaultRifle --type ThingDef --field BaseMarketValue

# Check storyteller, difficulty, queued incidents, and recent incidents
subcore link storyteller

# Read recent in-game messages, letters, and archived notifications
subcore link messages --limit 15

# Inspect active Harmony patches (confirm your patch attached cleanly)
subcore link patches --mod myname.coolmod
subcore link patches --target DoAttack
```

### Trigger test actions without clicking Dev Mode menus

Instead of clicking through Dev Mode menus over and over to recreate the same scenario, drive it straight from your terminal:

```bash
# Spawn items or pawns with stuff, quality, count, and faction
subcore link spawn Gun_AssaultRifle --quality Masterwork --x 120 --z 120
subcore link spawn Mech_Scyther --count 2 --faction mechanoid

# Trigger any IncidentDef (forced by default; pass --no-force to check normal conditions)
subcore link incident RaidEnemy --points 800

# Control time or fast-forward simulation ticks/days
subcore link time --pause
subcore link time --speed superfast
subcore link time --ticks 2500
subcore link time --days 1

# Manipulate a specific pawn (damage, heal, kill, add_hediff, remove_hediff, draft/undraft)
subcore link pawn <idOrName> --action add_hediff --hediff Flu --severity 0.4
subcore link pawn <idOrName> --action heal
subcore link pawn <idOrName> --draft

# Discover and run parameterless RimWorld [DebugAction] entries
subcore link dev-action --list --search weather
subcore link dev-action <name>
```

### Prove your mod survives saving and loading

Many of the nastiest RimWorld mod bugs only surface after `Scribe` saves and reloads a `MapComponent`, `ThingComp`, or `HediffComp`. Run a full in-game save-and-reload round-trip with one command:

```bash
subcore link save-reload --save-name roundtrip-check
```

Run it right after spawning or exercising your mod's features, then check `subcore log` and `subcore link overview` to make sure nothing vanished, nulled out, or threw during `ExposeData()`.

Once you have a sequence of spawns, ticks, and checks you want to run after every refactor, turn it into an automated test with [Scenarios and compatibility](06-scenarios-and-compatibility.md).

## Live C# inspection, read-only eval, and tracepoints

When colony summaries and logs do not show enough detail, you can peek inside live objects, evaluate safe expressions, or watch method calls fire in real time without littering your code with `Log.Message(...)` calls.

### Walk live object graphs safely with `inspect`

`subcore link inspect <path>` walks live C# objects in RimWorld's memory via reflection. Strict caps on depth, item count, cycles, and response bytes ensure inspecting a `Map` or `Pawn` never stalls the game or floods your terminal.

Supported root paths: `game`, `map`, `pawn:<id>`, `thing:<id>`, `def:<name>`, `static:<Type>`, and `comp:<Type>`.

```bash
# Inspect a pawn's needs tracker
subcore link inspect "pawn:12345.needs" --depth 3

# Inspect a custom MapComponent or GameComponent by type
subcore link inspect "comp:MyMod.CoolMapComponent" --depth 2 --limit 25

# Read static state on a class
subcore link inspect "static:Verse.Find" --depth 1
```

Defaults are `--depth 2` (max `5`), `--limit 20` items per container (max `50`), and `--max-bytes 4096`.

### Query live state with read-only `eval`

`subcore link eval <expr>` evaluates a safe, **read-only** C# expression on RimWorld's main thread. It supports member chains, parameterless getters, and LINQ-style `Count`, `Where`, `First`, and `Select` queries without risking accidental state mutation:

```bash
# Count colonists currently drafted
subcore link eval "map.mapPawns.FreeColonists.Count(p => p.Drafted)"

# Check the current game tick
subcore link eval "game.tickManager.TicksGame"
```

Pass `--max-bytes <n>` if you need to adjust the response size limit (default: `4096`).

### Watch live method calls with auto-unpatching `trace`

When a method fires too often, never fires, or receives unexpected arguments, attach a temporary Harmony tracepoint:

```bash
subcore link trace "MyMod.CoolComp.CompTick" --limit 15 --timeout-ms 5000
```

Target `Namespace.Type.Method`, or disambiguate overloads with `Namespace.Type.Method(Args)`. Subcore records calls and arguments until `--limit <n>` (default `20`, max `50`) or `--timeout-ms <n>` (default `5000`) is reached, then **automatically unpatches itself** so no stray debug hooks stay behind.

## Finding lag and performance bottlenecks

Players notice late-game TPS drops immediately, and guessing which tick loop or Harmony patch is responsible wastes hours. Sample live ticks-per-second (TPS), tick-list counts, and memory usage directly:

```bash
# Sample 60 ticks of TPS, tick lists, and memory
subcore link perf --ticks 60
```

When TPS is lower than expected, add opt-in per-method profiling with `--profile-methods`:

```bash
# Rank the slowest active mod tick methods and Harmony patches over 120 ticks
subcore link perf --ticks 120 --profile-methods --top 15
```

Subcore dynamically wraps active mod component tick methods and Harmony patches **only** for that sampling window, then unpatches them cleanly the instant sampling finishes. That gives you real method timings with zero overhead during normal play.

## Screenshots and IMGUI layout checks

Visual bugs (misaligned apparel sprites, overlapping IMGUI labels, clipped buttons at 1.25x UI scale) are much faster to fix when you can inspect both the pixels and the widget geometry straight from the terminal.

### Capture PNGs with `subcore capture`

```bash
# List currently open RimWorld windows
subcore capture windows

# Capture the full game screen
subcore capture screen --out screen.png --max-width 1280

# Capture a specific open window (or omit <window> for the topmost window)
subcore capture window Dialog_ModSettings --out settings.png

# Render any ThingDef or PawnKindDef cleanly (single angle or all 4 cardinal rotations)
subcore capture def Gun_AssaultRifle --size 256 --out rifle.png
subcore capture def MyMod_Turret --all-rotations --size 256 --out turret.png

# Center the camera and capture the live map
subcore capture map --x 120 --z 115 --zoom 18 --out base.png
```

**Headless and background captures:**

- `subcore capture def` renders defs directly and **works even when the game was launched with `--window hidden`**.
- `subcore capture map` and `subcore capture screen` also work in a hidden game, but the picture shows only the map, without the interface.
- `subcore capture window` needs a drawn interface. On Linux, launch with `--window virtual` (Subcore runs Xvfb automatically) to get one without opening a desktop window. Otherwise use `--window visible`.

### Catch overlapping or clipped widgets with `ui-tree`

Screenshots show *that* a dialog looks off; `subcore link ui-tree` tells you *which* widgets are overlapping or overflowing without squinting at pixels:

```bash
# Inspect all open IMGUI windows, widget rects, and automatic layout warnings
subcore link ui-tree

# Focus on one window by class name or title substring
subcore link ui-tree --window Dialog_ModSettings --limit 10
```

`ui-tree` reports each open window's bounds, UI scale, discovered widgets, and geometric layout warnings so you can fix IMGUI math quickly and verify it after a hot reload.

## Debugging player `.rws` bug reports safely

When a player sends a 40 MB `.rws` save file saying their colony froze after installing your mod, opening it in a text editor crawls and loading it in your personal RimWorld install risks tangling your own mod list and saves. Subcore gives you two dedicated tools to handle player saves cleanly.

### Fast forensic triage with `subcore save inspect`

`subcore save inspect <file>` stream-parses the `.rws` XML without loading the entire file into memory and prints a compact, bounded forensic summary (under 4 KB by default):

```bash
subcore save inspect ./bug-report.rws
```

In seconds, it surfaces:

- The save's RimWorld version and active mod list (in load order), plus any mods missing from your local install.
- Missing `defName` references and where they appear.
- Broken, null, or dangling `Scribe` cross-references.
- Orphaned polymorphic nodes (leftover `ThingComp`, `Hediff`, or map/game/world components from removed or renamed classes).

Narrow the summary to your mod's footprint with `--mod <packageId>` (and tune list limits with `--limit <n>`):

```bash
subcore save inspect ./bug-report.rws --mod myname.coolmod --limit 25
```

### Isolated reproduction with `subcore save replay`

Once you know what is inside the save, boot it inside a completely isolated test profile:

```bash
# Load the player's save in an isolated profile and advance 300 ticks
subcore save replay ./bug-report.rws --ticks 300
```

By default, Subcore prepares a dedicated `save-replay` test profile (change it with `--profile <name>`), copies the save there, launches RimWorld, waits for it to load (up to `--timeout <seconds>`, default `180`), and optionally advances `--ticks <n>` simulation ticks over `Subcore.Link`. Your personal RimWorld saves and `ModsConfig.xml` are never touched.

Want to review the generated profile setup before launching RimWorld? Pass `--dry-run`:

```bash
subcore save replay ./bug-report.rws --dry-run
```

Once the replayed save is running, every live tool on this page (`subcore log`, `subcore link inspect`, `subcore link trace`, `subcore link perf`, and `subcore deploy --hot`) works directly against that player's colony.

## Where to go next

- Turn your live checks into repeatable automated tests and verify cross-mod compatibility in [Scenarios and compatibility](06-scenarios-and-compatibility.md).
- Configure test profiles, window defaults, and safety boundaries in [Configuration and safety](07-configuration-and-safety.md).
- Keep every command and flag at hand in the [Command cheat sheet](08-command-cheat-sheet.md).
- Hit a snag launching RimWorld or connecting `Subcore.Link`? Check [Troubleshooting](09-troubleshooting.md).
- Want the full end-to-end overview? See [The complete guide](02-complete-guide.md).
