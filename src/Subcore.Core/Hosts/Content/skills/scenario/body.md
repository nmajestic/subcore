# Deterministic RimWorld Scenarios

Turn bug reports, balance targets, and regression checks into repeatable YAML or JSON scenarios under `Scenarios/<name>.yaml`.

## Workflow

1. **Author a focused scenario:** Define minimal setup steps (`spawn`, `incident`, `time`, `pawn`, `dev_action`, `save_and_reload`) and numeric or string assertions in `Scenarios/<name>.yaml`.
2. **Confirm baseline before editing:** Run `subcore_scenario` before changing code or XML to confirm the failure or record baseline numbers.
3. **Verify after fixing:** Re-run `subcore_scenario` after your change to prove the fix with concrete metrics (ticks, TPS, counts, wealth).

## Stochastic & Error Rules

- Use `seeds: [...]` or `repeat: N` when testing probabilistic behavior such as storyteller pacing, raid frequency, or RNG-dependent outcomes.
- Keep `allow_errors: false` (the default) so zero log errors are implicitly asserted on every run without extra boilerplate.
- Keep `run_ticks` / `run_days` and `map_size` as small as needed for fast, token-efficient execution.

## Multi-Seed Authoring & Reference

- For multi-seed scenario authoring, pacing sweeps, or batch execution, delegate to the `runner` subagent.
- For the full schema, setup step parameters, assertion metrics/operators, and examples, read [references/scenario-format.md](./references/scenario-format.md).
