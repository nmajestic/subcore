# Subcore Evaluation Suite

This directory contains the evaluation harness and runbooks for measuring Subcore's impact on task pass rate, token usage, tool-call efficiency, wall time, and skill/subagent triggering across coding agent hosts.

## Files

- `evals/Subcore.Evals/` — Headless C# evaluation harness and automated task verifier supporting `claude-code` (`claude`), `antigravity-cli` (`agy`), `t3-code` (`t3`), and `mock`.
- `evals/gui-runbook.md` — Manual evaluation checklist and telemetry estimation rules for **Claude Desktop (Code tab)**, **Antigravity App**, and **T3 Code**.

## Quick Start

### 1. Run Built-in Self-Test (No LLM Tokens)

```bash
dotnet run --project evals/Subcore.Evals -- --self-test
```

### 2. Run a Single Task

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode with-subcore \
  --tasks <task-id>
```

### 3. Run Full Host Comparison (`with-subcore` vs `without-subcore`)

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host claude-code \
  --mode compare \
  --max-parallel 2
```

For Antigravity CLI:

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host antigravity-cli \
  --mode compare
```

For T3 Code CLI (with isolated `--base-dir` settings and optional `--provider`, `--model`, and `--worktree`):

```bash
dotnet run --project evals/Subcore.Evals -- \
  --host t3-code \
  --provider claudeAgent \
  --model claude-sonnet-4-6 \
  --worktree main \
  --mode compare
```

Results are written to `evals/results/<timestamp>/results.json` and `evals/results/<timestamp>/results.md` (or `--output-dir <path>`).

### 4. GUI Host Manual Evaluation

Follow the step-by-step checklist in `evals/gui-runbook.md` to evaluate **Claude Desktop (Code tab)**, **Antigravity App**, and **T3 Code**, using `dotnet run --project evals/Subcore.Evals -- verify` for automated pass/fail verification.
