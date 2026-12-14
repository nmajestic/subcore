# Scenario Testing

Subcore scenarios let you run deterministic, repeatable in-game simulations against RimWorld 1.7 and assert on colony state, TPS, def values, and log errors. Scenarios can be written in **YAML** or **JSON**.

## Running Scenarios

```bash
subcore scenario run path/to/scenario.yaml
```

---

## Scenario Format Reference

### Top-Level Fields

| Field | Type | Default | Description |
| --- | --- | --- | --- |
| `name` | string | filename | Scenario display name |
| `seed` | string | `"subcore-seed-1"` | Primary world/map seed |
| `repeat` | int | `1` | Runs `seed`, `seed-2`, ..., `seed-N` when `seeds` is empty |
| `seeds` | list of strings | `[]` | Explicit list of seeds (overrides `seed` + `repeat`) |
| `map_size` | int | `75` | Test map side length |
| `storyteller` | string? | `null` | Storyteller `defName` |
| `difficulty` | string? | `null` | Difficulty `defName` |
| `mods` | list of strings | `[]` | Extra mod `packageId`s to load |
| `fast_mode` | bool | `true` | Enables fast simulation mode |
| `storyteller_only_mode` | bool | `false` | Runs storyteller logic without full rendering |
| `allow_errors` | bool | `false` | When `false`, implicitly asserts `log_errors == 0` |
| `max_wall_seconds` | int | `300` | Wall-clock timeout per seed |
| `run_ticks` | int | `0` | Simulation duration in ticks (takes precedence over `run_days`) |
| `run_days` | number | `0` | Simulation duration in game days (`1` day = `60000` ticks) |
| `setup` | list of steps | `[]` | Ordered setup actions run before simulation |
| `assertions` | list of assertions | `[]` | Checks evaluated after the run completes |

*(JSON also accepts `run: { "ticks": ..., "days": ... }`.)*

### `setup` Step Types

Every step requires `type` plus step-specific parameters:

- `spawn` — spawn things/pawns on the map (e.g., `def`, `count`).
- `incident` — trigger a RimWorld incident `defName`.
- `time` — advance or set in-game time.
- `pawn` — modify a pawn using `action`: `damage`, `heal`, `kill`, `add_hediff`, or `remove_hediff`.
- `dev_action` — invoke a RimWorld dev action.
- `save_and_reload` — save the game and reload it to verify serialization round-trips.

### `assertions` Metrics & Operators

Each assertion specifies `metric`, optional `target` and `label`, and at least one operator:

**Metrics:**
- Numeric: `colonists`, `pawns` (optional `target` filter), `things` (optional `target` `defName`), `wealth`, `incident_count` (optional `target` `defName`), `tps_min`, `tps_mean`, `ticks_elapsed`, `days_elapsed`, `log_errors`
- String: `def_field` (`target` field path), `program_state`

**Operators:**
- Numeric: `equals` (or `equal_to`), `min`, `max`, `between: [min, max]`
- String: `string_equals`, `contains`

---

## Examples

### 1. Item Spawn & Serialization Check (YAML)

```yaml
name: super-snack-smoke
seed: snack-1
repeat: 2
map_size: 75
run_ticks: 600
allow_errors: false

setup:
  - type: spawn
    def: MyMod_SuperSnack
    count: 5
  - type: save_and_reload

assertions:
  - metric: things
    target: MyMod_SuperSnack
    min: 5
    label: "Snacks survive save/reload"
  - metric: tps_mean
    min: 60
```

### 2. Multi-Day Raid & Performance Budget (JSON)

```json
{
  "name": "raid-tps-budget",
  "seeds": ["alpha-1", "alpha-2", "alpha-3"],
  "storyteller": "Cassandra",
  "difficulty": "Rough",
  "run_days": 1.0,
  "max_wall_seconds": 180,
  "setup": [
    { "type": "incident", "def": "RaidEnemy" }
  ],
  "assertions": [
    { "metric": "incident_count", "target": "RaidEnemy", "min": 1 },
    { "metric": "tps_min", "min": 30, "label": "No severe TPS drop" },
    { "metric": "colonists", "between": [1, 20] }
  ]
}
```
