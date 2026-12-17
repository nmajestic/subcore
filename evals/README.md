# Subcore Evaluation Suite

This directory contains the evaluation harness, task definitions, starting mod fixtures, and runbooks for measuring Subcore's impact on RimWorld 1.7 modding tasks across coding agent hosts.

## Files

- `evals/tasks.json` — Task specifications (`15` offline tasks + `3` `requires_game: true` live-game tasks).
- `evals/repos/` — Minimal RimWorld 1.7 starting repositories (zero Ludeon binaries or assets).
- `evals/Subcore.Evals/` — Headless C# evaluation harness and automated task verifier supporting `claude-code` (`claude`), `antigravity-cli` (`agy`), `t3-code` (`t3`), and `mock`.
- `evals/gui-runbook.md` — Manual evaluation checklist and telemetry rules for **Claude Desktop (Code tab)**, **Antigravity App**, and **T3 Code**.

## Verifier Architecture

`TaskVerifier` validates task outputs using Subcore's real analyzers rather than raw substring checks:

- **XML patches (`02`, `03`)** — Executed through `PatchEngine.DryRun` and `PatchEngine.ApplyPatches` against synthetic vanilla/mod `<Defs>`, verifying actual post-patch numeric values (halved Stool `costStuffCount`, Royalty-conditional `+25%` `MarketValue` via `MayRequire="Ludeon.RimWorld.Royalty"`).
- **Harmony 3.0 patches (`06`, `07`, `08`, `10`, `18`)** — Built with `dotnet build`, checked with `HarmonyPatchReader` + `HarmonyPatchChecker` against RimWorld 1.7 reference assemblies (`Krafs.Rimworld.Ref`), and inspected with Roslyn syntax trees for `PatchAll(Assembly)`, and `CodeMatcher` usage. `ClampPostfixChecker` runs the syntax tree of clamping postfixes on sample values. IL body / JIT-inlining checks and live IL match dry-runs require a full RimWorld 1.7 game install.
- **Scenarios (`09`, `17`)** — Parsed strictly with `ScenarioParser.ParseFile` with no regex fallback; unparseable YAML/JSON fails verification.
- **C# comps, UI, jobs, and performance (`05`, `11`, `13`, `15`)** — Verified with Roslyn syntax trees and `RoslynModAnalyzer` (catching per-tick LINQ such as `.ToArray()`, unthrottled `CompTick()`, and comment-only bypasses).
- **Starlight docs (`14`) and translations (`12`)** — Validated with `ModDocsService` and `ModLinter`.

## Metrics & Execution Guarantees

- **Trigger precision / recall on `0/0`:** Reported as `N/A` (never `1.0` / `100.0%`) in both `results.json` and `results.md`.
- **Subagent metrics:** `Subagent Trigger Recall` and `Subagent Trigger Precision` are computed and rendered alongside skill trigger metrics in both JSON and Markdown.
- **Token breakdown:** Input, cache-read, and output tokens are broken out separately instead of collapsing cache reads 1:1 into a single total.
- **Infrastructure / quota / timeout isolation:** HTTP 429, rate-limit, quota, timeout, network, and host startup failures are counted separately as `infra_error` and excluded from pass rate, token totals, median tool calls, and median wall time.
- **Global plugin-state serialization:** Hosts that mutate global plugin state (`antigravity-cli` via `agy plugin enable/disable subcore`) run modes sequentially in `compare` mode and restore the original plugin state in a `finally` block even on failure.
- **Multi-trial (`--trials N`):** Computes unbiased `pass@k` estimates and per-task pass counts (`N=1` output stays backward-compatible).

## Quick Start

### 1. Run Built-in Self-Test (Fast, Offline, No Game, No LLM Tokens)

Validates `evals/tasks.json`, starting repo builds, pre-fix failures, golden positive fixtures for every task, adversarial cheat negatives, and T3 harness checks. Exits non-zero on any failure.

```bash
dotnet run --project evals/Subcore.Evals -- --self-test
```

### 2. Run a Single Task

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode with-subcore \
  --tasks 02-beginner-cheaper-patch
```

### 3. Run Full Host Comparison (`with-subcore` vs `without-subcore`)

Offline tasks only (live-game `requires_game: true` tasks are skipped automatically with an explicit message):

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode compare \
  --trials 3 \
  --max-parallel 2
```

For Antigravity CLI (modes execute sequentially to avoid global plugin-state races):

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host antigravity-cli \
  --mode compare \
  --trials 3
```

For T3 Code CLI (with isolated `--base-dir` settings and optional `--provider`, `--model`, and `--worktree`):

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host t3-code \
  --provider claudeAgent \
  --model claude-sonnet-4-6 \
  --worktree main \
  --mode compare \
  --trials 3
```

### 4. Live-Game Tasks (`requires_game: true`)

Tasks `16-live-deploy-silent-launch`, `17-live-scenario-run`, and `18-live-link-inspect` require a local RimWorld 1.7 install. They are skipped unless `--include-game` is passed and a valid RimWorld 1.7 install is detected. Every live-game task requires an isolated test profile configured for silent launch (`<volumeMaster>0</volumeMaster>` in `Prefs.xml`).

Each prompt names the keys its report must have. The verifier does not trust the report alone: it opens `profile_dir` and checks that `Config/Prefs.xml` is silent, `Config/ModsConfig.xml` lists the mod, and `Logs/Player.log` is recent and has no errors.

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode compare \
  --include-game \
  --trials 3
```

Results are written to `evals/results/<timestamp>/results.json` and `evals/results/<timestamp>/results.md` (or `--output-dir <path>`).

### 5. GUI Host Manual Evaluation

Follow the step-by-step checklist in `evals/gui-runbook.md` to evaluate **Claude Desktop (Code tab)**, **Antigravity App**, and **T3 Code**, using `dotnet run --project evals/Subcore.Evals -- verify --task <task-id> --workdir <path>` for automated pass/fail verification.

## Baseline Results

No baseline results are recorded for this version of the evaluation suite.

To record a new multi-trial baseline (offline tasks):

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode compare \
  --trials 3 \
  --max-parallel 2 \
  --output-dir evals/results/baseline-offline
```

To include the live-game tasks on a machine with RimWorld 1.7 installed (silent isolated profile with `<volumeMaster>0</volumeMaster>`):

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode compare \
  --include-game \
  --trials 3 \
  --output-dir evals/results/baseline-full
```
