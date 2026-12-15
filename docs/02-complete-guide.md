---
description: "A complete, human-friendly walkthrough of building, testing, debugging, and shipping RimWorld 1.7 mods with Subcore."
---

# The complete guide

If you have ever wanted to build a RimWorld 1.7 mod—whether that is a humble tray of trail rations, a custom crafting bench, a new colonist behavior, or a deep gameplay overhaul—this handbook walks you through the whole journey from your first folder to a clean Steam Workshop release.

Modding RimWorld used to involve a lot of blind guesswork: copying XML from a five-year-old forum post, restarting the game forty times a night just to nudge a button three pixels to the left, and squinting through a ten-thousand-line `Player.log` trying to figure out which mod threw an error. Subcore exists to take that grind away. It gives both you and your AI coding assistant a fast, safe workshop built specifically for RimWorld 1.7.

You do not need to memorize every command in this guide. Throughout each chapter, you will see both **what you can ask your AI assistant in plain English** and **the exact Subcore CLI commands running underneath**. If you have not installed Subcore yet, start with [Getting started](01-getting-started.md) first, then come right back here.

---

## 1. Before you write a line of code: how RimWorld 1.7 mods work

RimWorld is unusually friendly to modders once you see how its pieces stack together. Almost every mod you have ever subscribed to on the Steam Workshop is built out of four layers, ordered from simplest to most invasive:

1. **XML Defs (`1.7/Defs/`) — adding new stuff.**
   Everything concrete in RimWorld—meals, weapons, apparel, workbenches, research projects, crops, recipes, and incidents—is described by an XML *Def* (definition). Instead of filling out a hundred fields from scratch, you inherit from a vanilla base using `ParentName` (such as `MealBase` or `BaseWeaponNeolithic`) and override only what makes your item special: its label, nutrition, texture path, crafting cost, or stats.
2. **XML Patches (`1.7/Patches/`) — gently tweaking existing stuff.**
   Suppose you want simple meals to spoil a little slower, or you want a DLC weapon to be craftable at a machining table. Never copy and overwrite a whole vanilla XML file to do that—if two mods overwrite the same file, one of them loses. Instead, you write a tiny XPath patch that nudges just that one field in place, leaving every other mod's tweaks intact.
3. **C# Components — adding new behavior, state, or UI.**
   XML describes *what things are*, not *what they do over time*. When a building needs to track charge between saves (`ThingComp`), a colony map needs to track weather or custom zones (`MapComponent`), the whole save file needs global data (`GameComponent`), a colonist needs a multi-step custom task (`JobDriver`), or you want a custom settings panel or overlay (IMGUI windows), you step up to C#.
4. **Harmony 3.0 — the scalpel of last resort.**
   Sometimes the exact vanilla rule you want to change—say, how pawn mood breaks trigger or how raid points are calculated—has no XML knob and no C# hook. Harmony 3.0 lets your mod run code right before (`Prefix`) or right after (`Postfix`) a vanilla C# method, or carefully rewrite its instructions (`Transpiler`). It is powerful, which also means it is the easiest layer to conflict with other mods if used casually.

> **The golden rule of RimWorld modding:** Always pick the simplest layer that does the job. If a Def can do it, skip C#. If an XML Patch can do it, skip Harmony. Simpler mods load faster, survive RimWorld patches with fewer breakages, and play far nicer with a player's 200-mod load order.

---

## 2. Starting a project (or adopting an existing mod)

Every RimWorld 1.7 mod needs a tidy structure (`About/About.xml`, a `1.7/` version folder, and—when using C#—a `.csproj` that builds cleanly against RimWorld 1.7 without accidentally bundling game DLLs into your release). Subcore handles that setup for you whether you are starting fresh or modernizing an older repo.

### Starting a brand-new mod

Pick the template that matches the layer you need: `xml` for pure Defs and Patches, `csharp` for custom components and UI, or `harmony` when you know you need Harmony 3.0 patches.

> **Ask your AI assistant:** *"Scaffold a new RimWorld 1.7 XML mod called Trail Rations in my projects folder."*

Under the hood, Subcore runs:

```bash
subcore new "Trail Rations" --template xml
```

Need C# or Harmony instead? Swap `--template xml` for `--template csharp` or `--template harmony`. If you work in T3 Code with isolated git worktrees, pass `--t3` to include an opt-in `t3.json` worktree preset:

```bash
subcore new "Colony Ledger" --template csharp --t3
```

For a full hands-on tutorial that builds a real mod from `subcore new` to an in-game test, see [Your first mod](04-your-first-mod.md).

### Adopting an existing mod safely

Already have a RimWorld 1.5 or 1.6 mod sitting in a folder—or a 1.7 mod you built by hand—and want Subcore's build, lint, hot reload, and release tools? Always preview the plan first with `--dry-run`:

```bash
subcore adopt /path/to/MyOldMod --dry-run
subcore adopt /path/to/MyOldMod
```

By default, `subcore adopt` creates and switches to a dedicated `subcore/adopt` git branch before touching a single file. Your original branch stays completely untouched, so you can review every change in `git diff` and merge only when you are happy.

### Teaching your AI assistant your repo's habits

AI assistants do much better work when they know a project's exact conventions—where `1.7/` lives, how tests run, and which Subcore tools to call instead of guessing. Subcore generates a compact, repo-aware `AGENTS.md` plus small shim files for popular AI hosts:

```bash
subcore agents init .
subcore agents sync .
subcore agents check .
```

Use `init` once, `sync` whenever your repo layout changes (it updates Subcore's managed blocks without overwriting your own handwritten notes), and `check` to verify nothing has drifted. Read [Working with AI assistants](03-working-with-ai-assistants.md) to get the most out of Claude Code, Codex, Antigravity, and MCP tools.

---

## 3. Looking things up instead of guessing

If you have ever asked an AI assistant to write a RimWorld mod without local tooling, you have probably seen the classic failure mode: it confidently invents a RimWorld 1.4 field name that was renamed in 1.6, or patches a C# method whose signature changed in 1.7. That happens because models remember older game versions and cannot see your installed copy of RimWorld.

Subcore solves this cleanly—**without shipping or redistributing any RimWorld game files**. Instead, it builds a fast local index directly from *your* installed RimWorld 1.7 directory on disk. The index runs automatically the first time you query it, or you can build and inspect it yourself whenever you want:

```bash
subcore index --status
subcore index --lazy
```

With that local index in place, neither you nor your AI assistant ever has to guess how RimWorld 1.7 actually works.

### Exploring XML defs

Suppose you are creating a custom meal and want to inherit from vanilla's meal setup, check what XML tags `IngestibleProperties` actually accepts in 1.7, and see what references `MealSimple`:

> **Ask your AI assistant:** *"Look up `MealSimple` in RimWorld 1.7 and show me its resolved XML and the valid fields on `IngestibleProperties`."*

```bash
subcore def find MealSimple
subcore def show MealSimple
subcore def fields IngestibleProperties
subcore def usage IngestibleProperties.preferability
subcore def refs MealSimple
```

- `def find` searches across Core and installed DLCs.
- `def show` prints the fully resolved XML (with `ParentName` inheritance merged so you see what RimWorld actually loads).
- `def fields` lists the exact XML-mappable C# fields on any `Def` or nested properties class.
- `def usage` traces where RimWorld's C# code actually reads a Def field—invaluable when a field name sounds obvious but behaves subtly in-game.
- `def refs` shows every other Def that points to or from a given `defName`.

### Exploring RimWorld's C# code

When you step into C# components or Harmony patches, you can inspect the real RimWorld 1.7 assemblies just as easily:

> **Ask your AI assistant:** *"Find the C# type for `CompRefuelable`, check what calls its `ConsumeFuel` method, and read the decompiled source."*

```bash
subcore src find CompRefuelable
subcore src type RimWorld.CompRefuelable
subcore src callers RimWorld.CompRefuelable.ConsumeFuel
subcore src source RimWorld.CompRefuelable.ConsumeFuel
```

Instead of dumping a 2,000-line file into your lap, `subcore src` returns compact outlines, exact call graphs (`callers`, `callees`, `overrides`, `subtypes`), and just the decompiled method you asked for.

---

## 4. The everyday build-and-test loop

Once you have written a few XML defs or a C# class, your everyday rhythm settles into three quick steps: **preflight**, **deploy & launch**, and **check the log**.

### Catch mistakes in seconds before opening the game

Booting RimWorld takes tens of seconds; catching a typo in XML or a missing `Scribe_Values` call locally takes less than two. Run Subcore's compound preflight check before every launch:

```bash
subcore check --preflight
```

One command checks your XML defs against RimWorld 1.7's real C# schemas and references, dry-runs your XML patches, validates any compiled Harmony patches against the symbol graph, and runs static lint.

To run the static linter by itself—and let Subcore auto-fix safe mechanical issues—use:

```bash
subcore lint --fix
```

Subcore's linter is not just formatting trivia. For C# mods, it includes Roslyn semantic checks built specifically for RimWorld pitfalls: catching per-tick allocations inside `Tick()` methods that tank late-game TPS, spotting `ThingComp` or `MapComponent` fields that you forgot to serialize in `ExposeData()` (which would silently vanish on save/load), and flagging common API mistakes early.

### Launch a clean test game that protects your real saves

One of the best habits Subcore enforces is **strict isolation**. When you test a mod through Subcore, RimWorld boots into an isolated test profile with its own config folder, modlist, and save directory. Your personal colony saves, your Steam Workshop subscriptions, and your real `ModsConfig.xml` are never touched.

> **Ask your AI assistant:** *"Deploy my mod, launch a hidden test game with Harmony enabled, and show me any errors."*

```bash
subcore deploy --launch
```

`subcore deploy --launch` builds your mod, runs its unit tests, deploys it into RimWorld's `Mods/` folder, launches a clean test game, waits until the map finishes loading, and prints a clean error summary. You can tailor the launch with a few handy flags:

- `--profile <name>` (a named profile from your Subcore config, such as `harmony`) to load extra dependency mods alongside yours.
- `--no-map` to stop at the main menu when you only want to verify XML loading and Def resolution quickly.
- `--window visible` when you actually want to see and click around in the game window (by default, test launches run `--window hidden` so they never steal focus while you work).

For profile setup and safety guardrails, see [Configuration and safety](07-configuration-and-safety.md).

### Read clean, mod-grouped error summaries

Anyone who has debugged RimWorld manually knows the dread of opening `Player.log` and scrolling past thousands of harmless engine and startup lines. Subcore parses the log for you, deduplicates repeated errors, and groups everything by the mod that caused it:

```bash
subcore log
subcore log --full 1
subcore log --follow
subcore log --since <cursor>
```

- `subcore log` gives you a numbered, grouped summary of warnings and errors from the latest test run.
- `subcore log --full 1` expands item `#1` with its complete C# stack trace.
- `subcore log --follow` streams new errors live while you playtest and exits automatically when the game closes.
- `subcore log --since <cursor>` shows only entries logged after a previous read—great for confirming whether one specific action triggered a new error.

---

## 5. Editing live without waiting for restarts

Restarting RimWorld every time you tweak a weapon's damage, swap a PNG texture, or adjust a C# UI window is the number-one creativity killer in modding. When Subcore launches a test game, it quietly brings along **`Subcore.Link`**—a tiny in-game bridge over a local socket (works on both Linux and Windows) that turns your running RimWorld test colony into a live workshop.

### Push XML, texture, and C# changes straight into the running game

Keep RimWorld running in the background (or visible on a second monitor) and let Subcore push your edits straight into the live session:

```bash
subcore deploy --watch --hot-reload
```

Prefer to trigger updates manually—or let your AI assistant push a single edit and verify it right away? Use one-shot smart hot reload:

```bash
subcore deploy --hot
```

When you tweak an XML def, edit a texture, or change the body of a C# method, Subcore applies the delta directly to the running game in a couple of seconds—no main-menu reload required. And if you make a structural C# edit that the .NET runtime cannot hot-reload in place (such as adding a new class or changing a method signature), `subcore deploy --hot` automatically falls back to a clean build, deploy, and restart so your workflow never gets stuck.

### Poke, inspect, and test the live colony

With `Subcore.Link` connected, you do not have to hunt through RimWorld's Dev Mode menus by hand to set up a test situation. You can spawn items, trigger raids, fast-forward time, and verify save/load round-trips straight from the CLI (or ask your AI assistant to do it for you):

> **Ask your AI assistant:** *"Spawn 10 of my Trail Rations near the colonists, advance 2,500 ticks, save and reload the game, and confirm no errors appeared."*

```bash
subcore link overview
subcore link spawn TrailRations_Packet --count 10
subcore link incident RaidEnemy --points 500 --force
subcore link time --ticks 2500
subcore link save-reload
```

That last command—`subcore link save-reload`—is a quiet superpower. It saves the live colony and immediately reloads it, catching missing `ExposeData()` fields and broken cross-references right away instead of waiting for a player to report that their save broke three hours into a playthrough.

When something behaves strangely and logs alone do not tell the whole story, `Subcore.Link` also gives you safe live debugging tools:

```bash
subcore link inspect "map.mapPawns.FreeColonists[0]"
subcore link eval "game.tickManager.TicksGame"
subcore link trace RimWorld.Pawn_HealthTracker.AddHediff --limit 10
```

- `link inspect` walks live C# object graphs with strict depth and size caps so it never freezes the game.
- `link eval` evaluates a safe, read-only C# expression on RimWorld's main thread.
- `link trace` attaches a temporary Harmony tracepoint to a method, records up to `--limit` calls (or until `--timeout-ms` expires), and **automatically unpatches itself** so your test session stays clean.

### See what your mod actually looks like

Visual bugs—upside-down south/north textures, overlapping buttons, clipped labels—are easy to miss in text logs. Subcore can render PNG snapshots directly from the running game and inspect your IMGUI widget tree for layout problems:

```bash
subcore capture def TrailRations_Packet --all-rotations --out rations.png
subcore capture window Dialog_ModSettings --out settings.png
subcore capture map --out colony.png
subcore link ui-tree
```

`subcore capture` lets you (and vision-capable AI assistants) actually *look* at sprites, buildings in all four rotations, open UI panels, and the colony map, while `subcore link ui-tree` reports exact widget rectangles and flags clipped text or overlapping controls automatically. Dive deeper into live workflows in [Live testing and debugging](05-live-testing-and-debugging.md).

---

## 6. Playing nicely with other mods (Patches & Harmony 3.0)

Writing a mod that works alone is half the job; writing a mod that lives peacefully inside a player's 150-mod collection is what earns loyal subscribers. Subcore gives you dedicated tools to verify both XML patches and Harmony 3.0 patches before they ever meet a player's save.

### Dry-run XML XPath patches before launching

A single typo in an XPath query—like `/Defs/ThingDef[defName="MealSimple"]/ingestible` missing a level—can silently fail to match or hit the wrong Defs. Test your patches offline in under a second:

```bash
subcore patch test .
```

Subcore evaluates every patch operation against RimWorld 1.7's loaded Defs and shows you exactly which nodes matched, which missed, and what the resulting XML looks like.

### Write safer Harmony 3.0 patches

When you genuinely need Harmony 3.0, Subcore takes the guesswork out of method signatures, IL instructions, and mod conflicts:

> **Ask your AI assistant:** *"Inspect the IL of `RimWorld.FoodUtility.WillEat`, generate a Harmony 3.0 postfix skeleton, and check for conflicts with my installed mods."*

```bash
subcore harmony il RimWorld.FoodUtility.WillEat
subcore harmony patch new RimWorld.FoodUtility.WillEat
subcore harmony patch check .
subcore harmony conflicts .
subcore harmony transpile match --mod .
```

- `harmony il` prints compact, readable IL instructions for any RimWorld method so you know what you are targeting.
- `harmony patch new` generates a clean Harmony 3.0 patch skeleton with the exact RimWorld 1.7 signature.
- `harmony patch check` verifies your compiled patches against the symbol graph to make sure every target method and parameter still matches.
- `harmony conflicts` checks whether other installed mods already patch the same method (and warns you about destructive prefixes or overlapping transpilers).
- `harmony transpile match` dry-runs your IL patterns and compiled transpilers offline, so you find out immediately if an IL match fails—no game launch required.

### Test across a compatibility matrix

A mod that works with all DLCs installed might accidentally reference a *Biotech* or *Royalty* def without a conditional patch, crashing for players who only own the base game. `subcore compat` tests your mod automatically across multiple modlist profiles:

```bash
subcore compat .
```

Omitting `--profiles` runs all three built-in presets (`core-only`, `all-dlc`, and `harmony`) plus any custom profiles you define in your config—or pass `--profiles core-only,all-dlc,harmony` to test a specific subset—and reports any load errors, warnings, or missing dependencies per profile.

---

## 7. Testing automatically with scenarios, profiling, and real saves

Once your mod grows past a couple of files, manual "launch, click around, hope nothing broke" testing starts missing regressions. Subcore gives you three ways to test like a pro: automated scenarios, live method profiling, and isolated save replay.

### Repeatable seeded scenarios

A Subcore scenario is a short YAML or JSON file (usually saved under `<mod>/Scenarios/`) that describes a deterministic test: pick a map seed, spawn items or colonists, trigger an incident, advance N ticks, and assert on what happened—checking pawn counts, spawned things, zero log errors, and even TPS or memory allocation budgets.

```bash
subcore scenario validate Scenarios/smoke.yaml
subcore scenario run Scenarios/smoke.yaml
```

Because scenarios are seeded and automated, you can re-run them after every refactor—and let your AI assistant prove its fix actually works in RimWorld before telling you it is done. Learn how to author scenarios and compatibility matrices in [Scenarios and compatibility](06-scenarios-and-compatibility.md).

### Measure real colony performance

RimWorld players care deeply about late-game TPS (ticks per second). Instead of guessing whether your new `MapComponent` is slow, sample the running colony directly:

```bash
subcore link perf --ticks 120 --profile-methods
```

Subcore measures live TPS, tick-list counts, memory usage, and ranks the hottest active mod tick methods and Harmony patches over the sample window—so you immediately see if one of your methods is spending too much frame time.

### Debug player bug reports safely

Sooner or later, a player on Steam will leave a comment like *"My colony freezes after installing your mod, here's my save file!"* Loading a stranger's `.rws` save directly into your personal RimWorld folder is messy and risky. Subcore handles `.rws` saves safely in two steps:

```bash
subcore save inspect /path/to/player-colony.rws
subcore save replay /path/to/player-colony.rws --ticks 300
```

- `subcore save inspect` stream-parses even huge `.rws` files without loading the whole file into memory, producing a compact (under 4 KB) forensic summary: RimWorld version, active mod list, colony size, and potential red flags.
- `subcore save replay` copies the save into an isolated test profile (`save-replay` by default), boots RimWorld against it, optionally advances `--ticks` via `Subcore.Link`, and captures the exact errors—all without ever touching your real saves or modlist.

---

## 8. Surviving RimWorld updates and shipping to the Steam Workshop

Building a mod is chapter one; keeping it healthy through RimWorld updates and shipping clean releases is what turns a weekend experiment into a mod players trust for years.

### See what broke after a RimWorld update

When Ludeon ships a RimWorld patch, you do not have to wait for bug reports to find out whether your mod was affected. Subcore keeps snapshots of indexed RimWorld builds and can diff them directly against your mod:

```bash
subcore diff builds
subcore diff impact <from-build> <to-build> .
subcore diff code <from-build> <to-build>
subcore diff defs <from-build> <to-build>
```

- `diff builds` lists the indexed RimWorld builds cached on your machine.
- `diff impact` cross-references every C# symbol, Harmony target, and XML def your mod touches against what changed between the two builds, giving you a targeted punch list of anything broken or renamed.
- `diff code` and `diff defs` let you inspect the underlying C# and XML changes across the game update.

### Keep your mod's documentation in sync

If you maintain docs alongside your mod (or publish to a shared docs site), Subcore can validate metadata and check sync state in one step:

```bash
subcore docs . --check
subcore docs .
```

### Stage a clean release for the Steam Workshop

When your mod passes preflight, scenarios, and compatibility checks, `subcore publish` prepares a clean, Workshop-ready release package. Always preview it first with `--dry-run`:

```bash
subcore publish . --bump patch --dry-run
subcore publish . --bump patch
```

Choose `--bump patch`, `--bump minor`, or `--bump major` (or `--version <x.y.z>`). Subcore validates the repo, bumps your version metadata, builds in Release mode, runs your tests, and stages both a clean release folder and a release `.zip`—**automatically stripping `Source/`, `.git/`, temporary artifacts, and dev-only files** so players only download what RimWorld actually needs.

Subcore intentionally never touches Steam credentials or uploads behind your back. Once `subcore publish` finishes, it prints a clear manual Workshop upload checklist so you can review the staged folder, update your Steam Workshop changelog, and hit publish with confidence.

---

## 9. What you've learned (Quick "I want to..." map)

Keep this map bookmarked whenever you want to jump straight to the right tool or deep-dive guide:

| I want to... | Run this command | Dive deeper |
| --- | --- | --- |
| Start a brand-new 1.7 mod | `subcore new "<name>" --template xml\|csharp\|harmony` | [Your first mod](04-your-first-mod.md) |
| Bring an existing mod into Subcore | `subcore adopt <mod> --dry-run` then `subcore adopt <mod>` | [Configuration and safety](07-configuration-and-safety.md) |
| Set up AI assistant instructions | `subcore agents init .` / `subcore agents sync .` | [Working with AI assistants](03-working-with-ai-assistants.md) |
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

Ready to build something real? Head to [Build your first mod](04-your-first-mod.md) to go from an empty folder to a working RimWorld 1.7 mod in about 10 minutes, or check out [Working with AI assistants](03-working-with-ai-assistants.md) to pair Subcore with your favorite AI coding tool.
