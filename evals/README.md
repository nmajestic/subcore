# Subcore Evaluation Suite

This directory contains the evaluation harness and runbooks for measuring Subcore's impact on task pass rate, token usage, tool-call efficiency, wall time, and skill/subagent triggering across coding agent hosts.

## Files

- `evals/run_evals.py` — Headless CLI evaluation harness supporting `claude-code` (`claude`), `antigravity-cli` (`agy`), and `mock`.
- `evals/gui-runbook.md` — Manual evaluation checklist and telemetry estimation rules for **Claude Desktop (Code tab)** and **Antigravity App**.

## Quick Start

### 1. Run Built-in Self-Test (No LLM Tokens)

```bash
python3 evals/run_evals.py --self-test
```

### 2. Run a Single Task

```bash
python3 evals/run_evals.py \
  --host claude-code \
  --mode with-subcore \
  --tasks <task-id>
```

### 3. Run Full Host Comparison (`with-subcore` vs `without-subcore`)

```bash
python3 evals/run_evals.py \
  --host claude-code \
  --mode compare \
  --max-parallel 2
```

For Antigravity CLI:

```bash
python3 evals/run_evals.py \
  --host antigravity-cli \
  --mode compare
```

Results are written to `evals/results/<timestamp>/results.json` and `evals/results/<timestamp>/results.md` (or `--output-dir <path>`).

### 4. GUI Host Manual Evaluation

Follow the step-by-step checklist in `evals/gui-runbook.md` to evaluate **Claude Desktop (Code tab)** and **Antigravity App**, using `evals/verifiers/verify_task.py` for automated pass/fail verification.
