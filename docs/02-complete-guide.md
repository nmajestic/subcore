---
title: "The complete guide"
description: "A complete, human-friendly handbook covering every stage of building, testing, debugging, and shipping RimWorld 1.7 mods with Subcore."
sidebar:
  order: 2
  label: The complete guide
---

This handbook walks you through the full lifecycle of a RimWorld 1.7 mod with Subcore: from choosing the right modding layer and looking up vanilla game internals, to hot-reloading live changes, testing compatibility across load orders, and staging a clean Steam Workshop release.

Throughout each section, you will see both **what you can ask your AI assistant in plain English** and **the exact `subcore` commands running underneath**. If you have not installed Subcore yet, start with [Getting started](01-getting-started.md), then come right back here.

## 1. How RimWorld 1.7 mods are layered

RimWorld is unusually approachable to mod once you see how its four layers fit together. Almost every mod on the Steam Workshop sits on one or more of these layers, ordered from simplest to most invasive:

1. **XML Defs (`1.7/Defs/`): adding new things.**
   Meals, weapons, apparel, workbenches, crops, research projects, recipes, and incidents are all defined by XML *Defs*. Instead of writing a hundred tags from scratch, you inherit from a vanilla base with `ParentName` (such as `MealBase` or `BaseWeaponNeolithic`) and specify only what makes your addition unique.
2. **XML Patches (`1.7/Patches/`): tweaking existing things.**
   Need simple meals to spoil slower or a DLC weapon to be craftable at a machining table? Never copy and replace a whole vanilla XML file, because whichever mod loads second wipes out the first. Write a small XPath patch that nudges just the target field in place while leaving every other mod's edits intact.
3. **C# Components: adding new behavior, saved state, or UI.**
   XML describes *what things are*, not *what they do over time*. When a building tracks charge across saves (`ThingComp`), a map tracks custom state (`MapComponent`), a colony stores global data (`GameComponent`), a pawn needs a multi-step task (`JobDriver`), or you want a custom settings window (IMGUI), step up to C#.
4. **Harmony 3.0: the scalpel of last resort.**
   When the vanilla rule you want to change has no XML field and no C# hook, Harmony 3.0 lets your mod run code right before (`Prefix`) or right after (`Postfix`) a vanilla method, or rewrite its IL instructions (`Transpiler`). Because multiple mods can patch the same method, Harmony is also the easiest layer to create conflicts if reached for too quickly.

> **Tip:** Always pick the simplest layer that solves the problem. If a Def can do it, skip C#. If an XML Patch can do it, skip Harmony. Simpler mods load faster, survive RimWorld patches with fewer breakages, and coexist far more peacefully inside a 200-mod load order.

## 2. Starting a project (or adopting an existing mod)

Every RimWorld 1.7 mod needs a clean repository layout: `About/About.xml`, a `1.7/` version folder, and (for C# mods) a `.csproj` that builds cleanly against RimWorld 1.7 without accidentally shipping vanilla DLLs. Subcore sets that up whether you are starting from scratch or modernizing an existing mod.

### Starting a brand-new mod

Pick the template that matches the layer you need: `xml` for pure Defs and Patches, `csharp` for custom components and UI, or `harmony` when you know you need Harmony 3.0 patches.

> **Ask your AI assistant:** *"Scaffold a new RimWorld 1.7 XML mod called Trail Rations in my projects folder."*

Under the hood, Subcore runs:

```bash
subcore new "Trail Rations" --template xml
```

Swap `--template xml` for `--template csharp` or `--template harmony` when you need code. If you work in T3 Code with isolated git worktrees, add `--t3` to include an opt-in `t3.json` preset:

```bash
subcore new "Colony Ledger" --template csharp --t3
```

For a hands-on walkthrough that builds a real mod from `subcore new` to a live hot reload, see [Build your first mod](04-your-first-mod.md).

### Adopting an existing mod safely

Already have a RimWorld 1.5 or 1.6 mod (or a hand-built 1.7 repo) and want Subcore's build, lint, hot reload, and publish tooling? Preview the plan first with `--dry-run`:

```bash
subcore adopt /path/to/MyOldMod --dry-run
subcore adopt /path/to/MyOldMod
```

By default, `subcore adopt` creates and switches to a dedicated `subcore/adopt` git branch before modifying anything. Your original branch stays untouched so you can inspect `git diff` calmly and merge only when ready.

### Teaching your AI assistant your repo's habits

AI assistants work noticeably better when a repository tells them its exact package ID, layout, and preferred verification commands. Subcore manages a compact `AGENTS.md` file (plus optional pointer shims for popular hosts):

```bash
subcore agents init .
subcore agents sync .
subcore agents check .
```

Run `init` once, `sync` whenever your repo structure changes (Subcore updates only its managed blocks and preserves your handwritten notes), and `check` to verify nothing has drifted. See [Working with AI assistants](03-working-with-ai-assistants.md) for host shims, prompts, and T3 Code setup.

## 3. Looking things up instead of guessing

Without local tooling, AI assistants often hallucinate RimWorld 1.4 field names or patch C# signatures that changed in 1.7. That happens because models remember older game versions and cannot read the installed game on your disk.

Subcore fixes this without shipping or redistributing any RimWorld files. Instead, it builds a local symbol graph and XML def index directly from *your* installed RimWorld 1.7 folder. The index builds automatically the first time you query it, or you can inspect and build it yourself:

```bash
subcore index --status
subcore index --lazy
```

### Exploring vanilla and DLC XML defs

Suppose you are designing a custom meal and want to inherit from vanilla's meal hierarchy, check which tags `IngestibleProperties` accepts in 1.7, and see what references `MealSimple`:

> **Ask your AI assistant:** *"Look up `MealSimple` in RimWorld 1.7 and show me its resolved XML and the valid fields on `IngestibleProperties`."*

```bash
subcore def find MealSimple
subcore def show MealSimple
subcore def fields IngestibleProperties
subcore def usage IngestibleProperties.preferability
subcore def refs MealSimple
```

- **`def find`** searches across Core and your installed DLCs.
- **`def show`** prints the fully resolved XML with `ParentName` inheritance merged (add `--raw` to see only the tags declared directly on that def).
- **`def fields`** lists the exact XML-mappable C# fields on any `Def` or nested properties class.
- **`def usage`** traces where RimWorld's C# code reads a specific Def field, which is invaluable when a field's name sounds obvious but its runtime behavior is subtle.
- **`def refs`** finds every other Def referencing or referenced by a given `defName`.

### Exploring RimWorld's C# code

When you step into C# components or Harmony patches, you can inspect the real RimWorld 1.7 assemblies without opening multi-thousand-line files:

> **Ask your AI assistant:** *"Find `CompRefuelable`, check what calls `ConsumeFuel`, and read the decompiled source."*

```bash
subcore src find CompRefuelable
subcore src type RimWorld.CompRefuelable
subcore src callers RimWorld.CompRefuelable.ConsumeFuel
subcore src source RimWorld.CompRefuelable.ConsumeFuel
```

`subcore src` gives you compact type outlines, call graphs (`callers`, `callees`, `refs`, `overrides`, `subtypes`), and just the decompiled method you asked for.

## 4. The everyday build-and-test loop

Once you have written a few defs or a C# class, your day-to-day workflow settles into three fast steps: **preflight**, **deploy and launch**, and **check the log**.

### Catch mistakes in seconds before launching

Booting RimWorld takes tens of seconds; catching a misspelled XML tag or a forgotten `Scribe_Values` call offline takes under two. Run Subcore's compound preflight check before launching:

```bash
subcore check --preflight
```

One command validates your XML defs against RimWorld 1.7's real C# schemas and references, dry-runs your XML patches, checks compiled Harmony patches against the symbol graph, and runs static lint.

To run the static linter on its own and let Subcore auto-fix safe mechanical issues, run:

```bash
subcore lint --fix
```

For C# mods, `subcore lint` includes RimWorld-specific Roslyn semantic checks. It spots per-tick allocations inside `Tick()` loops that drag down late-game TPS, flags `ThingComp` or `MapComponent` fields missing from `ExposeData()` (which would silently vanish on save/load), and catches common API mistakes early.

### Launch an isolated test game

Every test launch runs inside a sandboxed profile managed by Subcore, with its own config folder, `ModsConfig.xml`, saves, and `Player.log`. Your personal colonies and everyday Steam Workshop load order are never touched.

> **Ask your AI assistant:** *"Deploy my mod, launch a hidden test game with Harmony enabled, and show me any errors."*

```bash
subcore deploy --launch
```

`subcore deploy --launch` builds your mod, runs its unit tests, deploys it into RimWorld's `Mods/` folder, restarts the test game, waits until the map finishes loading, and prints a clean error summary. Handy launch options include:

- **`--profile <name>`:** load a named test profile from `config.json` (such as `harmony`) alongside your mod.
- **`--no-map`:** stop at the main menu when you only need to verify XML loading and def resolution quickly.
- **`--window visible`:** open a normal desktop window when you want to playtest visually (the default `--window hidden` keeps test launches out of your way).

See [Configuration and safety](07-configuration-and-safety.md) to set up named profiles and review Subcore's safety guardrails.

### Read mod-grouped error summaries

Instead of scrolling through thousands of harmless lines in `Player.log`, let Subcore deduplicate the noise and group errors and warnings by the mod that caused them:

```bash
subcore log
subcore log --full 1
subcore log --follow
subcore log --since <cursor>
```

- **`subcore log`** prints a numbered, mod-grouped summary from the latest test run.
- **`subcore log --full 1`** expands entry `#1` with its complete C# stack trace.
- **`subcore log --follow`** streams new issues live while you playtest and exits when the game closes.
- **`subcore log --since <cursor>`** shows only entries added after an earlier read, making it easy to verify whether a specific action triggered a new error.

## 5. Editing live without waiting for restarts

Restarting RimWorld every time you tweak a stat, adjust a sprite, or fix a UI button slows modding to a crawl. Whenever Subcore launches a test game, it loads **`Subcore.Link`**, an in-game bridge over a local socket (on both Linux and Windows) that turns your running test colony into an interactive workshop.

### Push XML, texture, and C# edits straight into the game

Leave the test game open and push edits automatically every time you save:

```bash
subcore deploy --watch --hot-reload
```

Or push changes on demand with one-shot smart hot reload:

```bash
subcore deploy --hot
```

Edited XML defs, updated `.png` textures, and changes inside C# method bodies apply directly to the running game in seconds. If you make a structural C# edit that the .NET 10 runtime cannot hot-reload in place (such as adding a class or changing a method signature), `subcore deploy --hot` automatically falls back to a clean build, deploy, and restart so your loop never stalls.

### Drive and inspect the live colony

With `Subcore.Link` connected, you do not have to click through Dev Mode menus by hand to set up a test case. Spawn items, trigger incidents, fast-forward time, and test save/load round-trips straight from the terminal:

> **Ask your AI assistant:** *"Spawn 10 of my Trail Rations near the colonists, advance 2,500 ticks, save and reload the game, and confirm no errors appeared."*

```bash
subcore link overview
subcore link spawn TrailRations_Packet --count 10
subcore link incident RaidEnemy --points 500 --force
subcore link time --ticks 2500
subcore link save-reload
```

`subcore link save-reload` is especially valuable: it saves the live colony and immediately reloads it, catching missing `ExposeData()` fields and broken cross-references right away instead of after a player loses a three-hour colony.

When logs alone do not explain a bug, inspect live C# objects, evaluate read-only expressions, or attach a temporary tracepoint:

```bash
subcore link inspect "map.mapPawns.FreeColonists[0]"
subcore link eval "game.tickManager.TicksGame"
subcore link trace RimWorld.Pawn_HealthTracker.AddHediff --limit 10
```

- **`link inspect`** walks live C# object graphs with strict depth, item, cycle, and byte caps so it never freezes the game.
- **`link eval`** runs a safe, read-only C# expression on RimWorld's main thread.
- **`link trace`** attaches a temporary Harmony tracepoint, records calls up to `--limit` (or `--timeout-ms`), and **automatically unpatches itself** afterward.

### Check visuals and UI geometry

Visual bugs (flipped north/south sprites, overlapping buttons, clipped labels) are hard to spot in logs. Capture PNGs straight from the running game and inspect your IMGUI layout tree:

```bash
subcore capture def TrailRations_Packet --all-rotations --out rations.png
subcore capture window Dialog_ModSettings --out settings.png
subcore capture map --out colony.png
subcore link ui-tree
```

`subcore capture` lets you and vision-capable AI assistants inspect sprites, building rotations, dialogs, and the map, while `subcore link ui-tree` reports exact widget bounds and flags clipped or overlapping controls automatically. Explore all live tools in [Live testing and debugging](05-live-testing-and-debugging.md).

## 6. Playing nicely with other mods (Patches and Harmony 3.0)

Making a mod work alone is only half the job; making it behave cleanly inside a player's 150-mod collection is what earns trust. Subcore gives you offline tools to verify XML patches, Harmony 3.0 patches, and multi-profile compatibility before players ever see a release.

### Dry-run XML XPath patches offline

One misplaced segment in an XPath query can silently match nothing or alter the wrong def. Dry-run your patches against RimWorld 1.7's loaded defs in under a second:

```bash
subcore patch test .
```

Subcore evaluates every `PatchOperation` and shows which nodes matched, which missed, and what the resulting XML looks like.

### Write safer Harmony 3.0 patches

When you genuinely need Harmony 3.0, Subcore checks method signatures, IL instructions, transpiler patterns, and cross-mod conflicts for you:

> **Ask your AI assistant:** *"Inspect the IL of `RimWorld.FoodUtility.WillEat`, generate a Harmony 3.0 postfix skeleton, and check for conflicts with my installed mods."*

```bash
subcore harmony il RimWorld.FoodUtility.WillEat
subcore harmony patch new RimWorld.FoodUtility.WillEat
subcore harmony patch check .
subcore harmony conflicts .
subcore harmony transpile match --mod .
```

- **`harmony il`** prints compact, readable IL instructions for any RimWorld method.
- **`harmony patch new`** generates a Harmony 3.0 patch skeleton matching the exact RimWorld 1.7 signature.
- **`harmony patch check`** verifies your compiled patches against the symbol graph so stale target names or parameter mismatches fail immediately.
- **`harmony conflicts`** reports other installed mods patching the same vanilla methods (add `--runtime` to inspect the live patch stack).
- **`harmony transpile match`** dry-runs IL match patterns and compiled transpilers offline without launching the game.

### Check a compatibility matrix across load orders

A mod tested with all five DLCs enabled can accidentally reference a Biotech or Royalty def without `MayRequire`, breaking for Core-only players. `subcore compat` tests your mod statically across multiple load-order profiles:

```bash
subcore compat .
```

Omitting `--profiles` runs all three built-in presets (`core-only`, `all-dlc`, and `harmony`) plus any custom profiles defined in `config.json`. You can also pass `--profiles core-only,all-dlc,harmony` to test a subset.

## 7. Automated scenarios, profiling, and real player saves

Once a mod grows past a few files, manual spot-checking starts missing regressions. Subcore gives you deterministic scenarios, live method profiling, and isolated `.rws` save forensics.

### Repeatable seeded scenarios

A scenario is a short YAML or JSON file (usually in `<mod>/Scenarios/`) that boots a seeded map, runs setup steps (spawns, incidents, time jumps, save/reload), and asserts on colony state, zero log errors, and TPS or allocation budgets:

```bash
subcore scenario validate Scenarios/smoke.yaml
subcore scenario run Scenarios/smoke.yaml
```

Because scenarios are deterministic and automated, you can re-run them after every refactor and ask your AI assistant to prove a fix works in-game before wrapping up. See [Scenarios and compatibility](06-scenarios-and-compatibility.md) for the full schema and examples.

### Measure real colony performance

RimWorld players feel TPS drops immediately. Instead of guessing whether a `MapComponent` or Harmony patch is slow, profile the live colony:

```bash
subcore link perf --ticks 120 --profile-methods
```

Subcore measures TPS, tick-list counts, and memory usage, then ranks the hottest active mod tick methods and Harmony patches over that window (and unpatches its profiling hooks immediately when done, leaving zero ongoing overhead).

### Debug player `.rws` bug reports safely

Loading a player's `.rws` save directly into your personal RimWorld folder risks tangling your saves and mod list. Handle bug-report saves cleanly in two steps:

```bash
subcore save inspect /path/to/player-colony.rws
subcore save replay /path/to/player-colony.rws --ticks 300
```

- **`subcore save inspect`** stream-parses even huge `.rws` files into a compact forensic summary (under 4 KB by default): RimWorld version, active mod list, missing defs, broken `Scribe` references, and orphaned components.
- **`subcore save replay`** copies the save into an isolated `save-replay` test profile, boots RimWorld against it, optionally advances `--ticks` via `Subcore.Link`, and captures errors without touching your personal saves.

## 8. Surviving RimWorld updates and shipping to the Steam Workshop

Shipping v1.0 is the beginning; surviving game patches cleanly and packaging tidy releases is what keeps a mod healthy over time.

### See what broke after a RimWorld patch

Subcore caches local indexes per RimWorld build. When Ludeon ships an update, compare the previous build against the new one before you even open your editor:

```bash
subcore diff builds
subcore diff impact <from-build> <to-build> .
subcore diff code <from-build> <to-build>
subcore diff defs <from-build> <to-build>
```

- **`diff builds`** lists every RimWorld build cached in your local index.
- **`diff impact`** cross-references every C# symbol, Harmony target, transpiler, and XML def your mod touches and gives you a focused list of what broke or needs review.
- **`diff code`** and **`diff defs`** let you inspect the underlying C# and XML changes across the update.

### Keep mod documentation in sync

If your mod maintains documentation pages (or publishes to a Starlight docs site), validate metadata and sync in one command:

```bash
subcore docs . --check
subcore docs .
```

### Stage a clean Steam Workshop release

When preflight, scenarios, and compatibility checks are green, preview and stage your release with `subcore publish`:

```bash
subcore publish . --bump patch --dry-run
subcore publish . --bump patch
```

Pick `--bump patch`, `--bump minor`, or `--bump major` (or `--version <x.y.z>`). Subcore validates the repo, bumps version metadata, builds in Release mode, runs tests, and stages a clean release folder and `.zip`, automatically stripping `Source/`, `.git/`, `Tests/`, `Scenarios/`, `docs/`, and dev-only config files.

Subcore never asks for Steam credentials or uploads behind your back. When staging finishes, it prints a manual Steam Workshop upload checklist so you can review the output and publish on your own terms.

## 9. Quick "I want to..." map

Keep this table handy whenever you want to jump straight to the right command or deep-dive guide:

| I want to | Run this command | Dive deeper |
| --- | --- | --- |
| Start a brand-new 1.7 mod | `subcore new "<name>" --template xml\|csharp\|harmony` | [Build your first mod](04-your-first-mod.md) |
| Bring an existing mod into Subcore | `subcore adopt <mod> --dry-run` then `subcore adopt <mod>` | [Configuration and safety](07-configuration-and-safety.md) |
| Set up AI assistant instructions | `subcore agents init .` / `subcore agents sync .` | [Working with AI assistants](03-working-with-ai-assistants.md) |
| Edit paths, test profiles, AI hosts, or model routing | `subcore config` / `subcore config --mod .` | [Configuration and safety](07-configuration-and-safety.md) |
| Let AI assistants split independent tasks across subagents | `subcore config parallel on --sync` | [Configuration and safety](07-configuration-and-safety.md#parallel-work) |
| Look up a vanilla Def or C# method | `subcore def show <defName>` / `subcore src source <target>` | [Command cheat sheet](08-command-cheat-sheet.md) |
| Catch XML, patch, Harmony, and C# issues fast | `subcore check --preflight` / `subcore lint --fix` | [Command cheat sheet](08-command-cheat-sheet.md) |
| Launch a clean, isolated test game | `subcore deploy --launch` | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Read mod-grouped errors from the last run | `subcore log` / `subcore log --full 1` | [Troubleshooting](09-troubleshooting.md) |
| Push XML, texture, or C# edits live | `subcore deploy --watch --hot-reload` / `subcore deploy --hot` | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Spawn items, trigger raids, or test save/reload | `subcore link spawn` / `incident` / `save-reload` | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Inspect live state, UI layout, or PNG renders | `subcore link inspect` / `ui-tree` / `subcore capture def` | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Dry-run XML patches or Harmony 3.0 patches | `subcore patch test .` / `subcore harmony patch check .` | [Scenarios and compatibility](06-scenarios-and-compatibility.md) |
| Test across Core, All DLC, and Harmony profiles | `subcore compat . --profiles core-only,all-dlc,harmony` | [Scenarios and compatibility](06-scenarios-and-compatibility.md) |
| Run repeatable seeded test scenarios | `subcore scenario run <file>` | [Scenarios and compatibility](06-scenarios-and-compatibility.md) |
| Profile TPS and hot C# methods | `subcore link perf --profile-methods` | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Inspect or replay a player's `.rws` save safely | `subcore save inspect <file>` / `subcore save replay <file>` | [Live testing and debugging](05-live-testing-and-debugging.md) |
| Check what broke after a RimWorld update | `subcore diff builds` / `subcore diff impact` | [Scenarios and compatibility](06-scenarios-and-compatibility.md) |
| Stage a clean Steam Workshop release | `subcore publish . --bump patch --dry-run` | [Configuration and safety](07-configuration-and-safety.md) |

Ready to try it hands-on? Head to [Build your first mod](04-your-first-mod.md) to go from an empty folder to a live-tested RimWorld 1.7 mod in about 10 minutes, or read [Working with AI assistants](03-working-with-ai-assistants.md) to pair Subcore with your favorite coding assistant.
