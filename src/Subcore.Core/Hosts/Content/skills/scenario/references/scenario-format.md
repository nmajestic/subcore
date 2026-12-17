# Subcore Scenario Format Reference

Scenarios live in `Scenarios/<name>.yaml` (or `.json`) and are parsed by `ScenarioParser`.

## Top-Level Fields

| Field | Type | Default | Notes |
| --- | --- | --- | --- |
| `name` | string | filename | Display name in reports. |
| `seed` | string | `"subcore-seed-1"` | Primary world/map seed. |
| `repeat` | int | `1` | Runs `seed`, `seed-2`, ..., `seed-N` when `seeds` is empty. |
| `seeds` | string[] | `[]` | Explicit seed list; overrides `repeat`. |
| `map_size` | int | `75` | Square map edge length. |
| `storyteller` | string? | `null` | Storyteller `defName` (e.g., `Cassandra`). |
| `difficulty` | string? | `null` | Difficulty `defName` (e.g., `Rough`). |
| `mods` | string[] | `[]` | Extra mod package IDs or names to load. |
| `fast_mode` | bool | `true` | Enables fast simulation mode. |
| `storyteller_only_mode` | bool | `false` | Runs storyteller simulation without full map overhead. |
| `allow_errors` | bool | `false` | When `false`, implicitly asserts `log_errors == 0`. |
| `max_wall_seconds` | int | `300` | Per-run wall-clock timeout. |
| `run_ticks` / `run.ticks` | int | `0` | Simulation ticks to advance (`run_ticks` wins if `> 0`). |
| `run_days` / `run.days` | double | `0.0` | Days to advance (`60000` ticks/day when `run_ticks == 0`). |
| `setup` | step[] | `[]` | Ordered setup actions before advancing ticks. |
| `assertions` | assertion[] | `[]` | Checks evaluated after the run completes. |

## Setup Step Types (`setup`)

Every step requires `type` plus scalar key/value parameters:

- `spawn`: Spawn items, buildings, or pawns (e.g., `def`, `count`, `x`, `z`).
- `incident`: Trigger an incident (e.g., `def`, `points`, `forced` defaulting to `true`).
- `time`: Set game speed or pause state (e.g., `speed`, `paused`).
- `pawn`: Mutate a pawn (`action`: `damage`, `heal`, `kill`, `add_hediff`, `remove_hediff`, `draft`, `undraft`; plus `target`, `amount`, `damage_def`, `hediff`, `severity`).
- `dev_action`: Invoke a RimWorld dev action by `name`.
- `save_and_reload`: Save and reload mid-scenario (e.g., `save_name`) to verify serialization persistence.

## Assertions (`assertions`)

Each assertion requires `metric` and at least one condition:

- **Metrics:** `colonists`, `pawns`, `things`, `wealth`, `incident_count`, `def_field`, `tps_min`, `tps_mean`, `ticks_elapsed`, `days_elapsed`, `log_errors`, `program_state`.
- **Optional fields:** `target` (defName/filter/path for `pawns`, `things`, `incident_count`, `def_field`), `label` (human-readable description).
- **Operators:** `equals` (or `equal_to`), `min`, `max`, `between: [min, max]`, `string_equals`, `contains`.

## Examples

### 1. Storyteller Pacing (Multi-Seed)

```yaml
name: "Cassandra Early Raid Pacing"
seed: pacing-base
repeat: 3
storyteller: Cassandra
difficulty: Rough
storyteller_only_mode: true
run_days: 15
assertions:
  - metric: incident_count
    target: RaidEnemy
    between: [1, 4]
    label: "At least one raid within 15 days"
  - metric: tps_mean
    min: 60
```

### 2. Building / Item Output Check

```yaml
name: "Smelter Steel Output"
seed: smelter-check
run_ticks: 6000
setup:
  - type: spawn
    def: Steel
    count: 50
    x: 35
    z: 35
assertions:
  - metric: things
    target: Steel
    min: 50
  - metric: def_field
    target: ThingDef.Steel.label
    contains: steel
```

### 3. Save / Reload Persistence Check

```yaml
name: "Mid-Run Save Reload"
seed: persist-1
run:
  ticks: 3000
setup:
  - type: pawn
    action: add_hediff
    target: Colonist_1
    hediff: Malnutrition
  - type: save_and_reload
    save_name: persist-check
assertions:
  - metric: program_state
    string_equals: Playing
  - metric: colonists
    min: 1
```
