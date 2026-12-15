---
description: "Launch isolated RimWorld test runs, hot-reload XML, textures, and C#, inspect live colony state, profile performance, capture screenshots, and replay player saves."
---

# Live testing and debugging

The slowest part of RimWorld modding has never been writing the code — it's waiting for the game to boot, squinting through a wall of `Player.log` text, spawning ten things by hand in Dev Mode, and restarting all over again because you forgot one semicolon or miscalculated a button's width.

Subcore flips that loop around. Instead of treating RimWorld like a black box you have to restart every two minutes, Subcore launches the game in a clean test profile with **Subcore Link** riding along inside it. Once the game is up, you can read grouped logs, hot-reload XML, textures, and C#, poke pawns and incidents, inspect live C# objects, profile lag spikes, grab screenshots, and even replay a player's `.rws` save — all straight from your terminal.

> **New here?** If you haven't built and deployed a mod yet, start with [Your first mod](04-your-first-mod.md). If you want an AI assistant to drive these commands for you, see [Working with AI assistants](03-working-with-ai-assistants.md).

## Clean test launches and readable logs

Every test run uses an isolated profile managed by Subcore, so your personal RimWorld saves, mod lists, and settings stay untouched. (You can customize profiles and safety rules in [Configuration and safety](07-configuration-and-safety.md).)

### Build, deploy, and launch in one command

The fastest way to kick off a live session from your mod folder is `subcore deploy --launch`:

```bash
subcore deploy --launch
```

That builds your mod, runs its tests, copies it into the mods folder, restarts the test game with your mod enabled, waits for the test map to finish loading, and immediately prints any errors it finds.

If your mod is already deployed and you just want to start (or restart) the test game, use `subcore launch`:

```bash
subcore launch --window visible --restart
```

Useful flags shared by `subcore deploy --launch` and `subcore launch`:

| Flag | What it does |
| --- | --- |
| `--profile <name>` | Pick a named test setup from your config file (default: `default`). |
| `--no-map` | Stop at the main menu instead of loading a test map — handy when you only need to check startup errors, defs, or main-menu UI. |
| `--window hidden\|virtual\|visible` | Choose how the game window runs: `hidden` (default, runs with `-NoWindow` out of your way), `virtual` (runs inside Xvfb on Linux so screenshots work without stealing focus), or `visible` (normal desktop window). |
| `--strict` | Fail the launch if a mod does not declare support for RimWorld 1.7. |
| `--restart` | On `subcore launch`, close any already-running test game before starting a fresh one. (`deploy --launch` restarts automatically.) |
| `--timeout <seconds>` | Change how long Subcore waits for the game to finish loading (default: `180`). |

When you're done testing and want to close the background test game cleanly:

```bash
subcore stop
```

### Reading errors without eye strain

Raw `Player.log` files bury the one exception you care about under thousands of harmless startup lines. `subcore log` parses the log from your last test run, deduplicates noise, and **groups errors and warnings by mod** so you can see immediately whether a problem came from your mod, a dependency, or the base game:

```bash
subcore log
```

From there, narrow in on what you need:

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

Using `--since <cursor>` is especially handy in scripts or back-to-back test steps: trigger an action, then check only the new log lines that action produced.

## Hot reload: change XML, textures, and C# without restarting

Waiting for RimWorld to reboot after tweaking a stat value, nudging a sprite, or fixing an `if` check adds up fast. Subcore lets you push changes straight into the running test game.

### Auto-reload while you edit

Start a watcher once and keep editing in your favorite IDE:

```bash
subcore deploy --watch --hot-reload
```

Every time you save a file in your mod folder, Subcore detects what changed and pushes XML defs, textures, and eligible C# edits directly into the connected game — no manual rebuild, no restart.

### One-shot smart hot reload

If you prefer to push changes on demand instead of keeping a watcher running, use `subcore deploy --hot`:

```bash
subcore deploy --hot
```

Subcore calculates what changed since the last sync and hot-reloads it. If you made a structural C# change that .NET's Edit-and-Continue cannot apply in place (a "rude edit"), `subcore deploy --hot` automatically falls back to a clean build, deploy, and restart. If you'd rather be told and decide for yourself instead of restarting automatically, add `--no-restart`:

```bash
subcore deploy --hot --no-restart
```

### Direct Link reload commands

You can also trigger each piece of hot reload directly through Subcore Link, or check what your running game supports:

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
| Updating textures (`.png` sprites, icons, apparel) | Instant | Subcore reloads the texture assets in memory without rebooting the game. |
| Editing C# method bodies (math, conditions, bug fixes, logging) | Instant | Roslyn emits a small IL delta and applies it to the running .NET 10 runtime. |
| Adding new classes, structs, or enums | Needs restart | Structural type additions can't be patched into an already-loaded assembly. |
| Adding, removing, or renaming fields/properties or changing method signatures | Needs restart | Existing live objects in memory already have fixed layouts. |
| Adding or rewiring Harmony patch attributes/hooks | Needs restart | Patch registration runs during mod startup and changes the call graph. |

In practice, 80% of day-to-day tuning and bug fixing is XML numbers, textures, and method-body logic — all of which now take a second instead of a minute.

## Poking the live colony with Subcore Link

Once a test game is running, **Subcore Link** gives you a direct line into RimWorld's main thread. Every `subcore link` command also accepts `--profile <name>` (if you have multiple profiles) and `--json` (for scripting).

### Reading live game state

Start by checking that the game is responsive, then inspect whatever part of the colony you're testing:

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

# Inspect active Harmony patches (great for checking whether your patch attached)
subcore link patches --mod myname.coolmod
subcore link patches --target DoAttack
```

### Driving the colony without clicking around

Instead of opening Dev Mode menus over and over to set up the same test case, script it directly:

```bash
# Spawn items or pawns with stuff, quality, count, and faction
subcore link spawn Gun_AssaultRifle --quality Masterwork --x 120 --z 120
subcore link spawn Mech_Scyther --count 2 --faction mechanoid

# Trigger any IncidentDef (with optional threat points or --force)
subcore link incident RaidEnemy --points 800 --force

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

Half of all nasty RimWorld mod bugs only show up after `Scribe` saves and reloads your `MapComponent`, `ThingComp`, or `HediffComp`. `save-reload` triggers a full in-game save and reload round-trip in one command:

```bash
subcore link save-reload --save-name roundtrip-check
```

Run it right after spawning or activating your mod's features, then run `subcore log` and `subcore link overview` to confirm nothing disappeared, nulled out, or threw during `ExposeData()`.

Once you have a sequence of spawns, ticks, and checks you want to repeat on every change, turn it into an automated test with [Scenarios and compatibility](06-scenarios-and-compatibility.md).

## Live C# inspection, expressions, and temporary tracepoints

Sometimes high-level colony summaries aren't enough — you need to look inside a specific `ThingComp`, check a private field, or watch a method fire in real time without scattering `Log.Message(...)` calls across your codebase.

### Walk live objects safely with `inspect`

`subcore link inspect <path>` walks live C# objects in RimWorld's memory using reflection. Every response is strictly capped on depth, item count, cycles, and total bytes, so inspecting a `Map` or `Pawn` never freezes the game or dumps megabytes into your terminal.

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

### Query the live state with `eval`

`subcore link eval <expr>` evaluates a safe, **read-only** C# expression on RimWorld's main thread. It supports member chains, parameterless getters, and LINQ-style `Count`, `Where`, `First`, and `Select` queries — without risking accidental state mutation:

```bash
# Count colonists currently drafted
subcore link eval "map.mapPawns.FreeColonists.Count(p => p.Drafted)"

# Inspect a single calculated value
subcore link eval "game.tickManager.TicksGame"
```

Use `--max-bytes <n>` if you need to adjust the response size cap (default: `4096`).

### Watch method calls with auto-unpatching `trace`

When a method is firing too often, not firing at all, or receiving weird arguments, attach a temporary Harmony tracepoint with `subcore link trace <target>`:

```bash
subcore link trace "MyMod.CoolComp.CompTick" --limit 15 --timeout-ms 5000
```

You can target `Namespace.Type.Method` or disambiguate overloads with `Namespace.Type.Method(Args)`. Subcore patches the method, records calls and arguments up to `--limit <n>` (default `20`, max `50`) or `--timeout-ms <n>` (default `5000`), and then **automatically unpatches itself**. You never leave stray debug hooks running in your test game.

## Finding lag and performance bottlenecks

Players notice TPS drops immediately, and guessing which tick loop or Harmony patch is causing them wastes hours. `subcore link perf` samples live ticks-per-second (TPS), tick-list counts, and memory usage over a short window:

```bash
# Sample 60 ticks of TPS, tick lists, and memory
subcore link perf --ticks 60
```

When TPS is lower than it should be, turn on opt-in per-method profiling with `--profile-methods`:

```bash
# Rank the slowest active mod tick methods and Harmony patches over 120 ticks
subcore link perf --ticks 120 --profile-methods --top 15
```

Subcore dynamically wraps active mod component tick methods and Harmony patches **only** for the duration of that sampling window and unpatches them cleanly the moment sampling ends. That means **zero overhead** during normal gameplay or whenever you aren't actively profiling.

## Screenshots and checking your UI layout

Visual bugs — misaligned apparel textures, overlapping IMGUI labels, clipped buttons at 1.25x UI scale — are much easier to catch when you can inspect both the pixels and the widget geometry from the terminal.

### Capturing PNGs with `subcore capture`

`subcore capture` takes crisp PNGs directly from the running game:

```bash
# See what windows are currently open
subcore capture windows

# Capture the full game screen
subcore capture screen --out screen.png --max-width 1280

# Capture a specific open window (or omit <window> for the topmost one)
subcore capture window Dialog_ModSettings --out settings.png

# Render any ThingDef or PawnKindDef cleanly — single angle or all 4 cardinal rotations
subcore capture def Gun_AssaultRifle --size 256 --out rifle.png
subcore capture def MyMod_Turret --all-rotations --size 256 --out turret.png

# Center the camera and capture the live map
subcore capture map --x 120 --z 115 --zoom 18 --out base.png
```

**Headless and background captures:**

- `subcore capture def` renders defs directly and **works even when the game was launched with `--window hidden`**.
- For full-screen, window, and map captures on Linux without popping up a desktop window, launch with `--window virtual` (Subcore spins up Xvfb automatically) or rely on Subcore's offscreen rendering path.

### Catching overlapping or clipped widgets with `ui-tree`

Screenshots show you *that* a dialog looks off; `subcore link ui-tree` tells you *which* widgets are colliding or overflowing without eyeballing pixels:

```bash
# Inspect all open IMGUI windows, widget rects, and automatic layout warnings
subcore link ui-tree

# Focus on one window by class name or title substring
subcore link ui-tree --window Dialog_ModSettings --limit 10
```

`ui-tree` reports each open window's bounds, UI scale, discovered widgets, and geometric layout warnings (such as overlapping or clipped widgets) so you can fix IMGUI math fast and verify the fix after a hot reload.

## Debugging real player bug reports with `.rws` saves

When a player sends you a 40 MB `.rws` save file saying "my colony broke after installing your mod," opening it in a text editor stalls your machine and loading it in your personal RimWorld install risks tangling up your own mod list and saves.

Subcore gives you two dedicated tools for player saves.

### Fast forensic triage with `subcore save inspect`

`subcore save inspect <file>` streams the `.rws` XML without ever loading the whole file into memory and emits a compact, bounded forensic summary (under 4 KB by default):

```bash
subcore save inspect ./bug-report.rws
```

In seconds, you get:

- The save's RimWorld version and active mod list (in load order), plus any mods missing from your local install
- Missing `defName` references and where they appear
- Broken, null, or dangling `Scribe` cross-references
- Orphaned polymorphic nodes (leftover `ThingComp`, `Hediff`, or map/game/world components from removed or renamed classes)

Narrow the report to your own mod's footprint with `--mod <packageId>` (and adjust list caps with `--limit <n>`):

```bash
subcore save inspect ./bug-report.rws --mod myname.coolmod --limit 25
```

### Safe reproduction with `subcore save replay`

Once you know what's in the save, spin it up inside a completely isolated test profile using `subcore save replay <file>`:

```bash
# Load the player's save in an isolated profile and advance 300 ticks
subcore save replay ./bug-report.rws --ticks 300
```

By default, Subcore prepares a dedicated `save-replay` test profile (change it with `--profile <name>`), copies the save into that isolated profile, launches RimWorld, waits for the save to load (up to `--timeout <seconds>`, default `180`), and optionally advances `--ticks <n>` simulation ticks through Subcore Link. Your personal RimWorld saves and `ModsConfig.xml` are never touched.

Want to inspect the generated profile setup before launching RimWorld? Pass `--dry-run`:

```bash
subcore save replay ./bug-report.rws --dry-run
```

Once the replayed save is running, every tool on this page — `subcore log`, `subcore link inspect`, `subcore link trace`, `subcore link perf`, and `subcore deploy --hot` — works directly against that player's colony.

## Where to go next

- Turn your live checks into repeatable automated tests and check for mod conflicts in [Scenarios and compatibility](06-scenarios-and-compatibility.md).
- Tune test profiles, window defaults, and safety boundaries in [Configuration and safety](07-configuration-and-safety.md).
- Keep a quick reference open with the [Command cheat sheet](08-command-cheat-sheet.md).
- Hit a snag launching RimWorld or connecting Subcore Link? Check [Troubleshooting](09-troubleshooting.md).
- Want the full end-to-end tour of every Subcore workflow? See the [Complete guide](02-complete-guide.md) or [Getting started](01-getting-started.md).
