# RimWorld 1.7 Jobs, WorkGivers, and `JobDriver` Toils

## Core Architecture

- **`JobDef`**: defines `driverClass`, `reportString`, `casualInterruptible`, and `playerInterruptible`. Inspect fields with `subcore_def(action="schema", target="JobDef")`.
- **`WorkGiverDef` + `WorkGiver_Scanner`**: scans `PotentialWorkThingsGlobal` / `PotentialWorkThingRequest` and emits `JobMaker.MakeJob(def, target)` in `JobOnThing` / `HasJobOnThing`.
- **`JobDriver`**: executes a sequence of `Toil` steps in `MakeNewToils()`, referencing `TargetIndex.A`, `TargetIndex.B`, or `TargetIndex.C`.

## Reservations, `Toil`s, and Failure Guards

1. Inspect existing vanilla implementations before writing a driver:
   - `subcore_src(action="subtypes", target="Verse.AI.JobDriver")`
   - `subcore_src(action="subtypes", target="RimWorld.WorkGiver_Scanner")`
2. Always reserve targets in `TryMakePreToilReservations(bool errorOnFailed)` via `pawn.Reserve(...)` for every `TargetIndex` used; never reserve inside `MakeNewToils()`.
3. Add `FailOn*` guards (`FailOnDespawnedNullOrForbidden`, `FailOnDestroyedNullOrForbidden`, `FailOnCannotTouch`) so jobs abort cleanly if targets disappear or become unreachable.
4. Keep `Toil.tickAction` lightweight and use `Toils_Goto`, `Toils_Reserve`, and `Toils_General.Wait` instead of reimplementing pathing or progress bars.
5. For hauling/multi-target jobs, validate stack counts and `Reserve` maxPawns/stackCount carefully to avoid reservation conflicts.

## Verification

1. Verify `JobDef` and `WorkGiverDef` XML references via `subcore_def` and build with `subcore_dev(action="build")`.
2. Verify in a live game (`subcore_link_read(action="pawns")`) or deterministic `subcore_scenario` that a pawn picks up the job, completes all toils, and releases reservations cleanly with zero `subcore_log` errors.
