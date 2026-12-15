---
description: "Run repeatable seeded RimWorld scenarios, catch cross-mod compatibility bugs across load orders, and see what a new RimWorld update actually breaks in your mod."
---

# Scenarios and compatibility

"Works on my machine" is the oldest curse in RimWorld modding. Your mod loads cleanly with Core, your test colony survives a quick afternoon playtest, you hit publish—and ten minutes later the Workshop comment section fills up with red errors from someone who doesn't own Biotech, someone running 200 mods, or someone on a save that broke after reloading.

Subcore gives you three safety nets so you catch those problems before players do:

- **Automated scenarios (`subcore scenario`)** boot RimWorld on fixed seeds, stage real in-game situations, fast-forward time, and verify both gameplay and performance with zero log errors.
- **Compatibility matrix checks (`subcore compat`)** test your mod's folders, defs, XML patches, and Harmony patches across different DLC and mod-list combinations in seconds—without launching the game.
- **RimWorld update diffs (`subcore diff`)** compare an older indexed build against a newly shipped RimWorld patch so you can see exactly which C# APIs, Harmony targets, or XML defs changed under your mod.

If you have not tried launching or hot-reloading a mod through `Subcore.Link` yet, start with [Live testing and debugging](05-live-testing-and-debugging.md) first—scenarios drive the exact same in-game bridge under the hood.

---

## Automated scenario testing (`subcore scenario`)

Manual playtesting is great for feel, terrible for regression checks. Every time you tweak a comp, a Harmony patch, or a custom incident, you do not want to spend ten minutes spawning items, triggering a raid, saving, reloading, and squinting at TPS numbers by hand.

A **scenario** is a small YAML or JSON file that automates the whole ritual:

1. Launches RimWorld into an isolated test profile (or connects to a running one) and initializes a deterministic seed.
2. Runs your `setup` steps—spawning items or pawns, firing incidents, modifying pawns, running debug actions, or saving and reloading the map.
3. Advances simulation time for a fixed number of ticks or in-game days.
4. Evaluates your `assertions`—checking colony state, def values, performance budgets, and error logs—and exits with a clear pass/fail report.

### Validating and running scenarios

Drop your scenario files in a `Scenarios/` folder inside your mod repo (for example, `Scenarios/save-roundtrip.yaml`), or keep them anywhere you like and pass the path directly.

Always validate a new or edited scenario first—it checks syntax, step types, metric names, and seed expansion in milliseconds without starting RimWorld:

```bash
# Validate one scenario file
subcore scenario validate Scenarios/save-roundtrip.yaml

# Or omit the file to validate every scenario under <mod>/Scenarios/
subcore scenario validate
```

When it looks good, run it:

```bash
# Launch RimWorld headless, run the scenario, and shut down cleanly
subcore scenario run Scenarios/save-roundtrip.yaml

# Run every scenario under <mod>/Scenarios/
subcore scenario run
```

A few flags make day-to-day iteration much faster:

| Flag | What it does |
| --- | --- |
| `--seed` `<seed>` | Override the scenario's seed(s). Pass a comma-separated list or repeat the flag to test extra seeds on the fly. |
| `--repeat` `<n>` | Override `repeat` to run `<n>` generated seeds (`<seed>`, `<seed>-2`, `<seed>-3`, ...). |
| `--running` | Reuse an already-running test game via `Subcore.Link` instead of booting a fresh process. |
| `--profile` `<name>` | Run inside a specific named test profile from `config.json`. |
| `--gui` | Show the RimWorld window instead of running headless (handy when debugging a surprise failure). |
| `--keep-open` | Leave the game running after the scenario finishes so you can inspect the aftermath. |
| `--storyteller-only` | Override `storyteller_only_mode` to step the storyteller without running full map ticks. |
| `--mod` `<path>` | Point to a specific mod folder instead of auto-discovering from the file or current directory. |
| `--json` | Emit the full structured report as JSON (great for CI scripts or AI assistants). |

### Scenario fields at a glance

Every top-level field is optional—Subcore fills in sensible defaults so a minimal smoke test can be ten lines long.

#### Identity and seed control

| Field | Default | Plain-English meaning |
| --- | --- | --- |
| `name` | File name | Friendly label shown in the pass/fail report. |
| `seed` | `"subcore-seed-1"` | Base RNG seed used to initialize the simulation. |
| `repeat` | `1` | How many seeds to run. `repeat: 3` with `seed: "raid"` expands to `raid`, `raid-2`, and `raid-3`. |
| `seeds` | `[]` | Explicit list of seeds (for example, `["alpha", "bravo", "charlie"]`). Takes priority over `seed` and `repeat`. |

#### World and environment

| Field | Default | Plain-English meaning |
| --- | --- | --- |
| `map_size` | `75` | Side length of the test map in cells. Keep it small for fast runs, or bump it up for stress tests. |
| `storyteller` | Game default | Storyteller `defName` to activate (for example, `Cassandra`, `Phoebe`, or `Randy`). |
| `difficulty` | Game default | Difficulty `defName` to activate (for example, `Peaceful`, `Rough`, or `LosingIsFun`). |
| `mods` | `[]` | Extra mod names or `packageId`s expected by the scenario. |

#### Execution and safety limits

| Field | Default | Plain-English meaning |
| --- | --- | --- |
| `fast_mode` | `true` | Run the simulation as fast as the machine allows rather than pacing at real-time speed. |
| `storyteller_only_mode` | `false` | Fast-forward storyteller incident checks without stepping full colony ticks—great for testing custom incident weights over long stretches. |
| `allow_errors` | `false` | By default, Subcore adds an implicit `log_errors == 0` check so any red error fails the run. Set to `true` only if you are intentionally testing error handling. |
| `max_wall_seconds` | `300` | Real-world timeout per seed in seconds. Prevents a runaway loop or stuck tick from hanging your terminal or CI job. |
| `run_ticks` | `0` | Number of game ticks to advance after `setup` completes (60 ticks = 1 real-time second at 1× speed; 2,500 ticks = 1 in-game hour; 60,000 ticks = 1 in-game day). |
| `run_days` | `0` | Number of in-game days to advance (converted to ticks at 60,000 ticks/day). If `run_ticks` is set above `0`, it takes precedence. |

> You can also group `ticks` or `days` inside a nested `run` mapping—an indented `run:` block in YAML (`ticks: 12000` or `days: 2` on the next line) or `"run": { "ticks": 12000 }` in JSON.

#### Steps and checks

| Field | Default | Plain-English meaning |
| --- | --- | --- |
| `setup` | `[]` | Ordered list of in-game actions to run before advancing time. |
| `assertions` | `[]` | Conditions evaluated at the end of each seed. Every assertion must pass for the seed to pass. |

### `setup` step types

Each item in `setup` has a `type` plus parameters for that action:

| Step `type` | What it does | Common parameters |
| --- | --- | --- |
| `spawn` | Spawns items (`ThingDef`) or pawns (`PawnKindDef`) on the current map. | `def` (or `kind`), `count` (1–100), `x`, `z`, `stuff`, `quality`, `faction` |
| `incident` | Triggers a RimWorld `IncidentDef` immediately. | `def` (for example, `RaidEnemy`), `points`, `forced` (`true`/`false`), `faction` |
| `time` | Changes playback speed/pause state or advances time mid-setup. | `speed` (`0`–`4`), `paused` (`true`/`false`), `ticks`, `days` |
| `pawn` | Modifies a specific pawn on the map. | `target` (name, label, or ID), `action`, plus action-specific params (see below) |
| `dev_action` | Invokes any parameterless `[DebugAction]` by name or substring. | `name` (for example, `HealAll`) |
| `save_and_reload` | Saves the game and immediately loads it back to verify `ExposeData()` serialization. | `save_name` (defaults to `subcore_roundtrip`) |

The `pawn` step supports five `action` values:

- `damage` — applies damage to `target` (optional `amount` and `damage_def`, such as `Cut` or `Blunt`).
- `heal` — heals non-permanent injuries and restores legs on `target`.
- `kill` — kills `target` immediately.
- `add_hediff` — adds the `HediffDef` named in `hediff` to `target`.
- `remove_hediff` — removes the first matching `HediffDef` named in `hediff` from `target`.

### `assertions` metrics and operators

Each entry in `assertions` names a `metric`, an optional `target` (when the metric inspects a specific def, pawn group, or method), an optional `label` for nicer failure messages, and at least one operator.

#### Colony and world metrics

| Metric | Needs `target`? | What it measures |
| --- | --- | --- |
| `colonists` | No | Number of free colonists on the current map. |
| `pawns` | Optional | Count of pawns matching a filter (defaults to `colonists`, or filters like `hostiles`, `animals`, `all`). |
| `things` | Optional | Count of things on the map matching a `ThingDef` `defName` (or all things if omitted). |
| `wealth` | No | Total colony wealth on the current map. |
| `incident_count` | Optional | Number of times a specific `IncidentDef` fired (or total incidents if omitted). |
| `def_field` | Yes | Live value of a loaded def field using `DefType.defName.field` (for example, `ThingDef.Steel.label`) or `defName.field`. |
| `program_state` | No | Current RimWorld `ProgramState` string (typically `Playing`). |
| `ticks_elapsed` | No | Total ticks advanced during the run. |
| `days_elapsed` | No | Total in-game days advanced during the run. |
| `log_errors` | No | Count of non-engine red errors recorded in `Player.log`. Checked implicitly as `equals: 0` unless `allow_errors: true`. |

#### Performance budget metrics

Catch tick-rate regressions and sneaky per-tick allocations before they turn late-game colonies into slideshows:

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

You can combine operators on the same assertion (such as both `min` and `max`), and you can mix colony assertions and performance budgets in the same scenario.

### Example 1: Item spawn and save/reload round-trip (YAML)

Save/load bugs are among the nastiest Workshop reports: everything works during a session, then breaks the next day when a player loads their save because a `Scribe_Values` or `Scribe_References` call was missed. Save this as `Scenarios/save-roundtrip.yaml`:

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

Swap `MealSurvivalPack` for your own custom `ThingDef` (or building, weapon, or apparel) and run:

```bash
subcore scenario validate Scenarios/save-roundtrip.yaml
subcore scenario run Scenarios/save-roundtrip.yaml
```

### Example 2: Multi-seed raid and performance budget check (JSON)

If your mod adds combat logic, AI jobs, or Harmony patches on tick loops, testing a single quiet seed is not enough. This JSON scenario runs three seeds, triggers a raid on each one, advances 6,000 ticks (2.4 in-game hours), and checks both gameplay stability and frame-time/allocation budgets. Save it as `Scenarios/raid-perf-budget.json`:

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

Validate and run it—or quickly test two extra seeds without editing the file:

```bash
subcore scenario validate Scenarios/raid-perf-budget.json
subcore scenario run Scenarios/raid-perf-budget.json
subcore scenario run Scenarios/raid-perf-budget.json --seed raid-seed-4,raid-seed-5
```

---

## Cross-mod compatibility checks (`subcore compat`)

A mod that looks spotless on your machine can still fail on a player's computer for completely mundane reasons:

- You always test with all five DLCs enabled, so you never noticed a def that references a Biotech gene without `MayRequire="Ludeon.RimWorld.Biotech"`.
- A conditional branch in `LoadFolders.xml` points at a folder that works when Harmony is installed, but silently drops a file or breaks a cross-reference on Core-only installs.
- An XML `PatchOperationFindMod` or XPath expression silently matches zero nodes when another mod is absent (or renames a node when another mod is present).
- Your Harmony prefix or transpiler collides with a popular library or overhaul mod on the same vanilla method.

`subcore compat` runs a static compatibility matrix across multiple mod-list profiles at once and deduplicates the findings so you see *which* profiles trigger *which* issues.

### Running `subcore compat`

From inside your mod folder (or passing a folder, `packageId`, or mod name):

```bash
# Test across all built-in profiles plus any custom profiles in config.json
subcore compat

# Test a specific subset of profiles
subcore compat --profiles core-only,all-dlc,harmony

# Treat warnings as failures (handy before a Workshop release or in CI)
subcore compat --strict
```

Subcore ships with three built-in profiles:

| Built-in profile | Active mods | Why it matters |
| --- | --- | --- |
| `core-only` | `Ludeon.RimWorld` + your mod | Catches accidental DLC dependencies, missing `MayRequire` tags, and broken non-DLC `LoadFolders.xml` paths. |
| `all-dlc` | Core + Royalty, Ideology, Biotech, Anomaly, Odyssey + your mod | Catches DLC interaction bugs, duplicate def names, and XPath clashes with official DLC patches. |
| `harmony` | All DLCs + `brrainz.harmony` + your mod | Activates Harmony-gated `LoadFolders.xml` branches and checks your Harmony patches in that load order. |

On top of those three, `subcore compat` automatically picks up any named profiles you define under `"profiles"` in `config.json`—for example, a `"combat-extended"` or `"popular-overhauls"` profile listing the `packageId`s of mods your players frequently pair with yours. See [Configuration and safety](07-configuration-and-safety.md) for how to define named profiles in `config.json`.

### What `subcore compat` catches

Each profile is analyzed across four areas:

- **Layout (`LoadFolders.xml`)** — verifies which conditional folders activate under each profile, catching missing directories, broken `IfModActive`/`IfModNotActive` gates, and files that accidentally vanish or collide between branches.
- **Defs (`MayRequire` and cross-references)** — checks which defs load or get gated out in each profile, flagging missing `MayRequire` attributes and broken references to defs that only exist in another DLC or mod.
- **XML patches (`PatchOperationFindMod` and XPath)** — evaluates your `Patches/` files against the active mod list in each profile, catching `PatchOperationFindMod` branch mistakes and XPath operations that silently match nothing.
- **Harmony patches** — scans your mod's Harmony patches against the target RimWorld methods and other mods present in the profile, flagging broken targets and cross-mod patch collisions.

### Digging deeper into a specific conflict

When `subcore compat` flags a Harmony collision or an XPath miss, two companion commands let you zoom right in:

- **Inspect Harmony collisions (`subcore harmony conflicts`)** — see every other installed mod patching the same vanilla methods as your mod, or check the live runtime patch stack in an active game:

  ```bash
  # Static check against installed mods in your mods folder
  subcore harmony conflicts

  # Live check against the currently running test game via Subcore.Link
  subcore harmony conflicts --runtime
  ```

- **Dry-run your XML patches (`subcore patch test`)** — test your entire `Patches/` folder or a single patch file against loaded defs to see exactly which XPath expressions matched, missed, or threw:

  ```bash
  # Dry-run all patches for the current mod
  subcore patch test

  # Focus on one stubborn patch file
  subcore patch test --file Patches/CombatTweaks.xml
  ```

---

## Handling RimWorld updates calmly (`subcore diff`)

Every RimWorld patch day used to mean the same fire drill: launch the game, read a wall of `MissingMethodException` and `Cross-reference` errors, decompile `Assembly-CSharp.dll` by hand, and hope you didn't miss a subtle XML change.

Because Subcore keeps a local index of every RimWorld build you have indexed on your machine, you can compare the previous build against the new one the moment Steam finishes downloading—before you even open your IDE.

### 1. Check which RimWorld builds are indexed

```bash
subcore diff builds
```

This prints the build keys stored in your local Subcore index (for example, the previous RimWorld 1.7 build and the newly updated build). If the new build is not listed yet, run `subcore index` once to index it alongside the older build.

### 2. See what actually affects your mod (`subcore diff impact`)

Instead of reading thousands of vanilla changes, start with `subcore diff impact`. It cross-references the code diff, def diff, Harmony targets, transpilers, and XML patches against your mod and classifies what is **broken**, **at risk**, or unaffected:

```bash
# Check impact on the mod in the current folder
subcore diff impact <from-build> <to-build>

# Check a specific mod folder
subcore diff impact <from-build> <to-build> path/to/my-mod

# Check every mod in your configured projects folder at once
subcore diff impact <from-build> <to-build> --all
```

If you maintain five or ten mods, `--all` gives you a single prioritized triage list across your entire catalog in seconds.

### 3. Inspect exact C# and XML changes (`subcore diff code` and `subcore diff defs`)

Once `subcore diff impact` points you to a changed method or def, inspect the exact diff directly from your terminal:

```bash
# Filter C# type and member changes to a specific type, with compact unified source diffs
subcore diff code <from-build> <to-build> --type Pawn_HealthTracker --source

# Narrow C# changes to a single namespace (use `subcore diff impact` to filter to one mod)
subcore diff code <from-build> <to-build> --namespace RimWorld

# Inspect changed XML defs by DefType or defName substring
subcore diff defs <from-build> <to-build> --def-type ThingDef --name Meal
```

Combined with `subcore compat` and your `Scenarios/` suite, a RimWorld update turns from a weekend-long guessing game into a calm, repeatable checklist:

1. Run `subcore diff impact <from-build> <to-build> --all` to see what broke.
2. Fix the flagged C# symbols, Harmony patches, or XML paths using `subcore diff code` and `subcore diff defs`.
3. Run `subcore compat --strict` to confirm every DLC and mod-list profile is clean.
4. Run `subcore scenario run` to prove your mod still loads, plays, saves, reloads, and hits its TPS budget on the new build.

---

## Where to go next

- Want to set up custom mod-list profiles in `config.json` for `subcore compat` and `subcore scenario --profile`? Read [Configuration and safety](07-configuration-and-safety.md).
- Need a quick refresher on live inspection, hot-reloading, or `.rws` save debugging? See [Live testing and debugging](05-live-testing-and-debugging.md).
- Looking for every flag and subcommand in one place? Check the [Command cheat sheet](08-command-cheat-sheet.md).
- Running into a scenario timeout, Link connection hiccup, or missing build index? See [Troubleshooting](09-troubleshooting.md).
