---
title: "Scenarios and compatibility"
description: "Run repeatable seeded RimWorld scenarios, catch cross-mod compatibility bugs across load orders, and see what a new RimWorld update breaks in your mod."
sidebar:
  order: 6
  label: Scenarios and compatibility
---

This guide covers Subcore's three automated safety nets: **seeded test scenarios (`subcore scenario`)** that verify gameplay, save/reload integrity, and TPS in a live game; **compatibility matrix checks (`subcore compat`)** that catch DLC and cross-mod issues offline; and **build diffs (`subcore diff`)** that show exactly what changed in your mod after a RimWorld update.

If you have not tried launching or hot-reloading a mod over `Subcore.Link` yet, read [Live testing and debugging](05-live-testing-and-debugging.md) first, because scenarios drive the exact same in-game bridge under the hood.

## Automated scenario testing (`subcore scenario`)

Manual playtesting is great for feel, but slow and unreliable for regression checks. Rather than spawning items, triggering a raid, saving, reloading, and checking TPS by hand after every edit, you can describe the whole test in a short YAML or JSON scenario file:

1. Subcore boots RimWorld into an isolated test profile (or attaches to a running one) with a fixed RNG seed.
2. It runs your ordered `setup` steps (spawning items or pawns, triggering incidents, running debug actions, or saving and reloading the map).
3. It advances simulation time for a set number of ticks or in-game days.
4. It evaluates every entry in `assertions` (colony state, def fields, performance budgets, and zero log errors) and prints a clear pass/fail report.

### Validating and running scenarios

Place scenario files in a `Scenarios/` folder inside your mod repository (such as `Scenarios/save-roundtrip.yaml`), or store them anywhere and pass the path directly.

Always validate a new or edited scenario first. Validation checks syntax, step types, metric names, and seed expansion in milliseconds without launching RimWorld:

```bash
# Validate one scenario file
subcore scenario validate Scenarios/save-roundtrip.yaml

# Or omit the file to validate every scenario under <mod>/Scenarios/
subcore scenario validate
```

Once validation passes, run the scenario:

```bash
# Launch RimWorld headless, run the scenario, and shut down cleanly
subcore scenario run Scenarios/save-roundtrip.yaml

# Run every scenario under <mod>/Scenarios/
subcore scenario run
```

Useful flags for faster iteration and debugging:

| Flag | What it does |
| --- | --- |
| `--seed <seed>` | Override the scenario's seed(s). Pass a comma-separated list or repeat the flag to test extra seeds on the fly. |
| `--repeat <n>` | Override `repeat` to run `<n>` generated seeds (`<seed>`, `<seed>-2`, `<seed>-3`, ...). |
| `--running` | Reuse an already-running test game via `Subcore.Link` instead of launching a fresh process. |
| `--profile <name>` | Run inside a specific named test profile from `config.json`. |
| `--gui` | Show the RimWorld window instead of running hidden (helpful when investigating a surprise failure). |
| `--keep-open` | Leave the game running after the scenario finishes so you can inspect the aftermath. |
| `--storyteller-only` | Override `storyteller_only_mode` to step the storyteller without running full map ticks. |
| `--mod <path>` | Point to a specific mod folder instead of auto-discovering from the file or current directory. |
| `--json` | Emit the full structured report as JSON for scripts or AI assistants. |

### Scenario fields at a glance

Every top-level field is optional. Subcore supplies sensible defaults so a smoke test can stay concise.

#### Identity and seed control

| Field | Default | What it controls |
| --- | --- | --- |
| `name` | File name | Friendly label shown in the pass/fail report. |
| `seed` | `"subcore-seed-1"` | Base RNG seed used to initialize the simulation. |
| `repeat` | `1` | Number of seeds to run. For example, `repeat: 3` with `seed: "raid"` expands to `raid`, `raid-2`, and `raid-3`. |
| `seeds` | `[]` | Explicit list of seeds (such as `["alpha", "bravo", "charlie"]`). Takes priority over `seed` and `repeat`. |

#### World and environment

| Field | Default | What it controls |
| --- | --- | --- |
| `map_size` | `75` | Side length of the test map in cells. Keep it small for fast runs, or raise it for stress tests. |
| `storyteller` | Game default | Storyteller `defName` to activate (for example, `Cassandra`, `Phoebe`, or `Randy`). |
| `difficulty` | Game default | Difficulty `defName` to activate (for example, `Peaceful`, `Rough`, or `Extreme`). |
| `mods` | `[]` | Extra mod names or `packageId`s expected by the scenario. |

#### Execution and safety limits

| Field | Default | What it controls |
| --- | --- | --- |
| `fast_mode` | `true` | Run the simulation as fast as your machine allows instead of pacing at real-time speed. |
| `storyteller_only_mode` | `false` | Fast-forward storyteller incident checks without stepping full colony ticks. Great for testing custom incident weights over long stretches. |
| `allow_errors` | `false` | By default, Subcore adds an implicit `log_errors == 0` check so any red error fails the run. Set to `true` only when intentionally testing error handling. |
| `max_wall_seconds` | `300` | Real-world timeout per seed in seconds, preventing runaway loops or stuck ticks from hanging your terminal. |
| `run_ticks` | `0` | Game ticks to advance after `setup` finishes (60 ticks = 1 real-time second at 1x speed; 2,500 ticks = 1 in-game hour; 60,000 ticks = 1 in-game day). |
| `run_days` | `0` | In-game days to advance (60,000 ticks/day). When `run_ticks` is greater than `0`, `run_ticks` takes precedence. |

> **Note:** You can also nest `ticks` or `days` inside a `run` block: an indented `run:` mapping in YAML (`ticks: 12000` or `days: 2`) or `"run": { "ticks": 12000 }` in JSON.

#### Steps and checks

| Field | Default | What it controls |
| --- | --- | --- |
| `setup` | `[]` | Ordered list of in-game actions executed before advancing time. |
| `assertions` | `[]` | Conditions evaluated at the end of each seed. Every assertion must pass for the seed to pass. |

### `setup` step types

Each item in `setup` specifies a `type` along with parameters for that action:

| Step `type` | What it does | Common parameters |
| --- | --- | --- |
| `spawn` | Spawns items (`ThingDef`) or pawns (`PawnKindDef`) on the active map. | `def` (or `kind`), `count` (1 to 100), `x`, `z`, `stuff`, `quality`, `faction` |
| `incident` | Triggers a RimWorld `IncidentDef` immediately. | `def` (such as `RaidEnemy`), `points`, `forced` (`true`/`false`, defaults to `true`), `faction` |
| `time` | Changes playback speed/pause state or advances time mid-setup. | `speed` (`0` to `4`), `paused` (`true`/`false`), `ticks`, `days` |
| `pawn` | Modifies a specific pawn on the map. | `target` (name, label, or ID), `action`, plus action-specific params (below) |
| `dev_action` | Invokes any parameterless `[DebugAction]` by name or substring. | `name` (such as `HealAll`) |
| `save_and_reload` | Saves the game and immediately reloads it to test `ExposeData()` serialization. | `save_name` (defaults to `subcore_roundtrip`) |

The `pawn` step supports seven `action` values:

- **`damage`:** applies damage to `target` (optional `amount` and `damage_def`, such as `Cut` or `Blunt`).
- **`heal`:** heals non-permanent injuries and restores legs on `target`.
- **`kill`:** kills `target` immediately.
- **`add_hediff`:** adds the `HediffDef` named in `hediff` to `target` (optional `severity` > 0; uses the def's default severity when omitted).
- **`remove_hediff`:** removes the first matching `HediffDef` named in `hediff` from `target`.
- **`draft`:** drafts a player-controlled pawn.
- **`undraft`:** undrafts a player-controlled pawn.

### `assertions` metrics and operators

Each assertion declares a `metric`, an optional `target` (for a specific def, pawn group, or method), an optional `label` for clear failure messages, and at least one operator.

#### Colony and world metrics

| Metric | Needs `target`? | What it measures |
| --- | --- | --- |
| `colonists` | No | Count of free colonists on the current map. |
| `pawns` | Optional | Count of pawns matching a filter (defaults to `colonists`, or `hostiles`, `animals`, `all`). |
| `things` | Optional | Count of things on the map matching a `ThingDef` `defName` (or all things if omitted). |
| `wealth` | No | Total colony wealth on the current map. |
| `incident_count` | Optional | Number of times a specific `IncidentDef` fired (or total incidents if omitted). |
| `def_field` | Yes | Live value of a loaded def field using `DefType.defName.field` (such as `ThingDef.Steel.label`) or `defName.field`. |
| `program_state` | No | Current RimWorld `ProgramState` string (typically `Playing`). |
| `ticks_elapsed` | No | Total ticks advanced during the run. |
| `days_elapsed` | No | Total in-game days advanced during the run. |
| `log_errors` | No | Count of non-engine red errors recorded in `Player.log`. Checked implicitly as `equals: 0` unless `allow_errors: true`. |

#### Performance budget metrics

Catch tick-rate regressions and per-tick allocations before they turn late-game colonies into slideshows:

| Metric | Needs `target`? | What it measures |
| --- | --- | --- |
| `tps_min` (or `min_tps`) | No | Lowest ticks-per-second observed during the run. |
| `tps_mean` | No | Average ticks-per-second across the run. |
| `max_method_ms` | Optional | Worst average method execution time in milliseconds. Omit `target` for the worst profiled method overall, or set `target` to a method symbol, substring, or mod name. |
| `max_alloc_bytes_per_tick` | Optional | Worst heap allocation in bytes per tick. Supports the same optional `target` matching as `max_method_ms`. |

#### Operators

| Operator | Works on | Passes when |
| --- | --- | --- |
| `equals` (alias: `equal_to`) | Numbers | Actual value equals the expected number. |
| `min` | Numbers | Actual value is greater than or equal to `min`. |
| `max` | Numbers | Actual value is less than or equal to `max`. |
| `between` | Numbers | Actual value falls inside `[min, max]` (inclusive). |
| `string_equals` | Strings | Actual value matches the expected string exactly. |
| `contains` | Strings | Actual value contains the expected substring. |

You can combine operators on the same assertion (such as both `min` and `max`) and mix gameplay assertions with performance budgets in one file.

### Example 1: Item spawn and save/reload round-trip (YAML)

Save/load bugs are among the hardest Workshop issues to catch manually: everything works during a session, then fails the next day because a `Scribe_Values` or `Scribe_References` call was missed. Save this as `Scenarios/save-roundtrip.yaml`:

```yaml
name: "Trail Rations save/reload check"
seed: "rations-roundtrip-1"
map_size: 75
fast_mode: true
allow_errors: false
max_wall_seconds: 180
run_ticks: 1800

setup:
  - type: spawn
    def: MealSurvivalPack
    count: 25
  - type: time
    ticks: 600
  - type: save_and_reload
    save_name: rations_roundtrip

assertions:
  - metric: program_state
    string_equals: Playing
    label: "Game returned cleanly to Playing state after reload"
  - metric: things
    target: MealSurvivalPack
    min: 1
    label: "Spawned items survived save and reload"
  - metric: def_field
    target: ThingDef.MealSurvivalPack.stackLimit
    min: 1
    label: "Def stayed intact after reload"
  - metric: log_errors
    equals: 0
    label: "Zero red errors across save and reload"
```

Replace `MealSurvivalPack` with your own `ThingDef` and run:

```bash
subcore scenario validate Scenarios/save-roundtrip.yaml
subcore scenario run Scenarios/save-roundtrip.yaml
```

### Example 2: Multi-seed raid and performance budget check (JSON)

If your mod adds combat logic, AI jobs, or tick-loop Harmony patches, a single quiet seed is not enough. This JSON scenario runs three seeds, forces a raid on each, advances 6,000 ticks (2.4 in-game hours), and checks both stability and frame-time/allocation budgets. Save it as `Scenarios/raid-perf-budget.json`:

```json
{
  "name": "Multi-seed raid and performance budget",
  "seeds": ["raid-seed-1", "raid-seed-2", "raid-seed-3"],
  "map_size": 100,
  "storyteller": "Cassandra",
  "difficulty": "Rough",
  "fast_mode": true,
  "allow_errors": false,
  "max_wall_seconds": 240,
  "run_ticks": 6000,
  "setup": [
    {
      "type": "spawn",
      "def": "Steel",
      "count": 100
    },
    {
      "type": "incident",
      "def": "RaidEnemy",
      "points": 500,
      "forced": true
    },
    {
      "type": "time",
      "speed": 3,
      "paused": false
    }
  ],
  "assertions": [
    {
      "metric": "program_state",
      "string_equals": "Playing",
      "label": "Colony stayed active through the raid"
    },
    {
      "metric": "colonists",
      "between": [1, 10],
      "label": "Colony did not wipe or duplicate pawns"
    },
    {
      "metric": "incident_count",
      "target": "RaidEnemy",
      "min": 1,
      "label": "Raid incident fired"
    },
    {
      "metric": "tps_min",
      "min": 30,
      "label": "Minimum TPS stayed playable"
    },
    {
      "metric": "tps_mean",
      "min": 45,
      "label": "Average TPS stayed healthy"
    },
    {
      "metric": "max_method_ms",
      "max": 2.0,
      "label": "No profiled mod method exceeded 2 ms mean"
    },
    {
      "metric": "max_alloc_bytes_per_tick",
      "max": 4096,
      "label": "Per-tick GC allocation stayed under 4 KB"
    }
  ]
}
```

Validate and run it, or test two extra seeds without editing the file:

```bash
subcore scenario validate Scenarios/raid-perf-budget.json
subcore scenario run Scenarios/raid-perf-budget.json
subcore scenario run Scenarios/raid-perf-budget.json --seed raid-seed-4,raid-seed-5
```

## Cross-mod compatibility checks (`subcore compat`)

A mod that looks clean on your machine can still break for players with different DLCs or load orders:

- You play with all five DLCs enabled, so you never noticed a def referencing a Biotech gene without `MayRequire="Ludeon.RimWorld.Biotech"`.
- A conditional branch in `LoadFolders.xml` works when Harmony is installed, but drops a file or breaks a reference on Core-only installs.
- An XML `PatchOperationFindMod` or XPath query silently matches nothing when another mod is missing or changes shape when another mod is active.
- A Harmony prefix or transpiler collides with a popular library or overhaul mod on the same vanilla method.

`subcore compat` runs a fast static matrix across multiple mod-list profiles without launching RimWorld and deduplicates findings so you see *which* profiles trigger *which* problems.

### Running `subcore compat`

From inside your mod folder (or by passing a folder, `packageId`, or mod name):

```bash
# Test across all built-in profiles plus any custom profiles in config.json
subcore compat

# Test a specific subset of profiles
subcore compat --profiles core-only,all-dlc,harmony

# Treat warnings as failures (handy before a Workshop release or in CI)
subcore compat --strict
```

Three built-in profiles come ready out of the box:

| Built-in profile | Active mods | Why it matters |
| --- | --- | --- |
| `core-only` | `Ludeon.RimWorld` + your mod | Catches accidental DLC dependencies, missing `MayRequire` tags, and broken non-DLC `LoadFolders.xml` paths. |
| `all-dlc` | Core + Royalty, Ideology, Biotech, Anomaly, Odyssey + your mod | Catches DLC interaction bugs, duplicate def names, and XPath clashes with official DLC patches. |
| `harmony` | All DLCs + `brrainz.harmony` + your mod | Activates Harmony-gated `LoadFolders.xml` branches and verifies your Harmony patches in that load order. |

On top of those three, `subcore compat` automatically includes any named profiles you declare under `"profiles"` in `config.json` (for example, popular frameworks or overhauls your players pair with your mod). See [Configuration and safety](07-configuration-and-safety.md#about-profiles).

### What `subcore compat` checks

Every profile is checked across four areas:

- **Layout (`LoadFolders.xml`):** verifies which conditional folders activate under each profile, catching missing folders, broken `IfModActive`/`IfModNotActive` gates, and colliding files between branches.
- **Defs (`MayRequire` and cross-references):** checks which defs load or get gated out in each profile, flagging missing `MayRequire` attributes and broken references to defs from other DLCs or mods.
- **XML patches (`PatchOperationFindMod` and XPath):** evaluates your `Patches/` files against each profile's active mods, catching branch mistakes and XPath queries that match zero nodes.
- **Harmony patches:** checks your compiled Harmony patches against RimWorld methods and other mods in the profile, flagging broken targets and cross-mod patch collisions.

### Zooming in on a conflict

When `subcore compat` flags a Harmony collision or an XPath miss, two focused commands let you inspect it closely:

**Inspect Harmony collisions (`subcore harmony conflicts`):** see every other installed mod patching the same vanilla methods, or query the live runtime patch stack in a running test game:

```bash
# Static check against installed mods in your mods folder
subcore harmony conflicts

# Live check against the currently running test game via Subcore.Link
subcore harmony conflicts --runtime
```

**Dry-run XML patches (`subcore patch test`):** evaluate your entire `Patches/` folder or a single file against loaded defs to see which XPath expressions matched, missed, or threw:

```bash
# Dry-run all patches for the current mod
subcore patch test

# Focus on one stubborn patch file
subcore patch test --file Patches/CombatTweaks.xml
```

## Handling RimWorld updates calmly (`subcore diff`)

Because Subcore caches a local symbol and def index for each RimWorld build you index, you can compare the previous build against a newly downloaded patch the moment Steam finishes updating, before even opening your IDE.

### 1. List indexed RimWorld builds

```bash
subcore diff builds
```

This prints the build keys stored in your local Subcore cache. If the newly updated build is not listed yet, run `subcore index` once to index it alongside the older build.

### 2. See what actually affects your mod (`subcore diff impact`)

Instead of reading thousands of vanilla changes, start with `subcore diff impact`. It cross-references the code diff, def diff, Harmony targets, transpilers, and XML patches against your mod and classifies every touched item as **broken**, **at risk**, or unaffected:

```bash
# Check impact on the mod in the current folder
subcore diff impact <from-build> <to-build>

# Check a specific mod folder
subcore diff impact <from-build> <to-build> path/to/my-mod

# Check every mod in your configured projects folder at once
subcore diff impact <from-build> <to-build> --all
```

If you maintain several mods, `--all` produces a single prioritized punch list across your entire catalog in seconds.

### 3. Inspect exact C# and XML diffs (`subcore diff code` and `subcore diff defs`)

Once `diff impact` points to a changed method or def, inspect the exact diff directly in your terminal:

```bash
# Filter C# type and member changes to a specific type, with compact unified source diffs
subcore diff code <from-build> <to-build> --type Pawn_HealthTracker --source

# Narrow C# changes to a single namespace (use `subcore diff impact` to filter to one mod)
subcore diff code <from-build> <to-build> --namespace RimWorld

# Inspect changed XML defs by DefType or defName substring
subcore diff defs <from-build> <to-build> --def-type ThingDef --name Meal
```

### A repeatable update-day checklist

Combining `diff`, `compat`, and `scenario` turns a RimWorld patch from guesswork into four calm steps:

1. Run `subcore diff impact <from-build> <to-build> --all` to see what broke.
2. Fix flagged C# symbols, Harmony patches, or XML paths using `subcore diff code` and `subcore diff defs`.
3. Run `subcore compat --strict` to confirm every DLC and mod-list profile is clean.
4. Run `subcore scenario run` to prove your mod still loads, plays, saves, reloads, and meets its TPS budget on the new build.

## Where to go next

- Define custom mod-list profiles in `config.json` for `subcore compat` and `subcore scenario run --profile` in [Configuration and safety](07-configuration-and-safety.md).
- Revisit live inspection, hot reloading, and `.rws` save debugging in [Live testing and debugging](05-live-testing-and-debugging.md).
- Browse every flag and subcommand on one page in the [Command cheat sheet](08-command-cheat-sheet.md).
- Hit a scenario timeout, Link hiccup, or missing build index? See [Troubleshooting](09-troubleshooting.md).
