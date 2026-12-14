#!/usr/bin/env python3
"""Headless CLI evaluation harness for Subcore (Claude Code, Antigravity CLI, and mock)."""

from __future__ import annotations

import argparse
import concurrent.futures
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
import unittest
from typing import Any


REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_TASKS_FILE = REPO_ROOT / "evals" / "tasks.json"
DEFAULT_VERIFIER_SCRIPT = REPO_ROOT / "evals" / "verifiers" / "verify_task.py"


def _normalize_name(name: str) -> str:
    """Normalize a skill or subagent identifier for matching."""
    cleaned = name.strip()
    if ":" in cleaned:
        cleaned = cleaned.split(":", 1)[1]
    return cleaned


def _dedupe_preserve_order(items: list[str]) -> list[str]:
    seen: set[str] = set()
    result: list[str] = []
    for item in items:
        if item and item not in seen:
            seen.add(item)
            result.append(item)
    return result


def _extract_skill_from_path(file_path: str) -> str | None:
    """Extract skill directory name if file_path points to a SKILL.md file."""
    if not file_path:
        return None
    normalized = file_path.replace("\\", "/").rstrip("/")
    parts = [p for p in normalized.split("/") if p]
    if len(parts) >= 2 and parts[-1].lower() == "skill.md":
        return parts[-2]
    return None


def _record_tool_use(
    tool_name: str,
    tool_input: dict[str, Any],
    tool_counts: dict[str, int],
    triggered_skills: list[str],
    triggered_subagents: list[str],
) -> None:
    if not tool_name:
        return
    tool_counts[tool_name] = tool_counts.get(tool_name, 0) + 1

    lower_name = tool_name.lower()
    if lower_name == "skill":
        skill = (
            tool_input.get("skill")
            or tool_input.get("skill_name")
            or tool_input.get("name")
        )
        if isinstance(skill, str) and skill.strip():
            triggered_skills.append(skill.strip())
    elif lower_name in {"read", "read_file", "view_file"}:
        path = (
            tool_input.get("file_path")
            or tool_input.get("Path")
            or tool_input.get("path")
            or tool_input.get("AbsolutePath")
        )
        if isinstance(path, str):
            skill = _extract_skill_from_path(path)
            if skill:
                triggered_skills.append(skill)
    elif lower_name in {"agent", "task", "invoke_subagent", "delegate_task"}:
        subagent = (
            tool_input.get("subagent_type")
            or tool_input.get("TypeName")
            or tool_input.get("type_name")
            or tool_input.get("Role")
            or tool_input.get("role")
            or tool_input.get("name")
        )
        if isinstance(subagent, str) and subagent.strip():
            triggered_subagents.append(subagent.strip())
        elif lower_name == "delegate_task":
            triggered_subagents.append("delegate_task")


def _parse_usage_dict(usage: dict[str, Any]) -> tuple[int, int, int]:
    """Return (input_tokens, output_tokens, cache_read_tokens) from a usage dict."""
    inp = int(usage.get("input_tokens") or usage.get("prompt_tokens") or 0)
    out = int(usage.get("output_tokens") or usage.get("completion_tokens") or 0)
    cache_read = int(
        usage.get("cache_read_input_tokens")
        or usage.get("cache_read_tokens")
        or usage.get("cached_input_tokens")
        or 0
    )
    return inp, out, cache_read


def _parse_json_lines_or_blob(raw_output: str) -> list[dict[str, Any]]:
    """Parse NDJSON lines or a single JSON object/array into a list of event dicts."""
    text = raw_output.strip()
    if not text:
        return []

    events: list[dict[str, Any]] = []
    for line in text.splitlines():
        stripped = line.strip()
        if not stripped or not stripped.startswith(("{", "[")):
            continue
        try:
            parsed = json.loads(stripped)
        except json.JSONDecodeError:
            continue
        if isinstance(parsed, dict):
            events.append(parsed)
        elif isinstance(parsed, list):
            events.extend(item for item in parsed if isinstance(item, dict))

    if events:
        return events

    try:
        parsed = json.loads(text)
    except json.JSONDecodeError:
        return []
    if isinstance(parsed, dict):
        return [parsed]
    if isinstance(parsed, list):
        return [item for item in parsed if isinstance(item, dict)]
    return []


def parse_claude_transcript(raw_output: str) -> dict[str, Any]:
    """Parse Claude Code `--output-format stream-json` or `json` stdout into telemetry."""
    events = _parse_json_lines_or_blob(raw_output)
    tool_counts: dict[str, int] = {}
    triggered_skills: list[str] = []
    triggered_subagents: list[str] = []

    result_usage: tuple[int, int, int] | None = None
    msg_usage_by_id: dict[str, tuple[int, int, int]] = {}
    anonymous_msg_usages: list[tuple[int, int, int]] = []
    duration_ms: int | None = None

    for idx, event in enumerate(events):
        etype = event.get("type")

        if etype == "assistant":
            message = event.get("message")
            if isinstance(message, dict):
                content = message.get("content")
                if isinstance(content, list):
                    for block in content:
                        if isinstance(block, dict) and block.get("type") == "tool_use":
                            t_name = str(block.get("name") or "")
                            t_input = block.get("input")
                            if not isinstance(t_input, dict):
                                t_input = {}
                            _record_tool_use(
                                t_name,
                                t_input,
                                tool_counts,
                                triggered_skills,
                                triggered_subagents,
                            )
                usage = message.get("usage")
                if isinstance(usage, dict):
                    parsed_u = _parse_usage_dict(usage)
                    msg_id = message.get("id")
                    if isinstance(msg_id, str) and msg_id:
                        msg_usage_by_id[msg_id] = parsed_u
                    else:
                        anonymous_msg_usages.append(parsed_u)

        elif etype == "tool_use":
            t_name = str(event.get("name") or "")
            t_input = event.get("input")
            if not isinstance(t_input, dict):
                t_input = {}
            _record_tool_use(
                t_name,
                t_input,
                tool_counts,
                triggered_skills,
                triggered_subagents,
            )

        elif etype == "result" or ("usage" in event and etype is None):
            usage = event.get("usage")
            if isinstance(usage, dict):
                result_usage = _parse_usage_dict(usage)
            if isinstance(event.get("duration_ms"), (int, float)):
                duration_ms = int(event["duration_ms"])

    if result_usage is not None:
        inp, out, cache_read = result_usage
    else:
        all_usages = list(msg_usage_by_id.values()) + anonymous_msg_usages
        inp = sum(u[0] for u in all_usages)
        out = sum(u[1] for u in all_usages)
        cache_read = sum(u[2] for u in all_usages)

    return {
        "input_tokens": inp,
        "output_tokens": out,
        "cache_read_tokens": cache_read,
        "total_tokens": inp + out + cache_read,
        "tool_calls": {
            "total": sum(tool_counts.values()),
            "by_tool": tool_counts,
        },
        "triggered_skills": _dedupe_preserve_order(triggered_skills),
        "triggered_subagents": _dedupe_preserve_order(triggered_subagents),
        "duration_ms": duration_ms,
    }


def parse_agy_transcript(raw_output: str) -> dict[str, Any]:
    """Parse Antigravity CLI (`agy`) `stream-json` or `json` stdout into telemetry."""
    events = _parse_json_lines_or_blob(raw_output)
    tool_counts: dict[str, int] = {}
    triggered_skills: list[str] = []
    triggered_subagents: list[str] = []

    result_usage: tuple[int, int, int] | None = None
    turn_usages: list[tuple[int, int, int]] = []
    duration_ms: int | None = None

    for event in events:
        etype = event.get("type")

        if etype == "assistant":
            message = event.get("message")
            if isinstance(message, dict):
                content = message.get("content")
                if isinstance(content, list):
                    for block in content:
                        if isinstance(block, dict) and block.get("type") in {
                            "tool_use",
                            "tool_call",
                        }:
                            t_name = str(block.get("name") or block.get("tool") or "")
                            t_input = (
                                block.get("input")
                                or block.get("arguments")
                                or {}
                            )
                            if not isinstance(t_input, dict):
                                t_input = {}
                            _record_tool_use(
                                t_name,
                                t_input,
                                tool_counts,
                                triggered_skills,
                                triggered_subagents,
                            )
                usage = message.get("usage")
                if isinstance(usage, dict):
                    turn_usages.append(_parse_usage_dict(usage))

        elif etype in {"tool_use", "tool_call"}:
            t_name = str(event.get("name") or event.get("tool") or "")
            t_input = event.get("input") or event.get("arguments") or {}
            if not isinstance(t_input, dict):
                t_input = {}
            _record_tool_use(
                t_name,
                t_input,
                tool_counts,
                triggered_skills,
                triggered_subagents,
            )

        elif etype == "item.completed":
            item = event.get("item")
            if isinstance(item, dict) and item.get("type") in {
                "tool_call",
                "tool_use",
            }:
                t_name = str(item.get("name") or item.get("tool") or "")
                t_input = item.get("arguments") or item.get("input") or {}
                if not isinstance(t_input, dict):
                    t_input = {}
                _record_tool_use(
                    t_name,
                    t_input,
                    tool_counts,
                    triggered_skills,
                    triggered_subagents,
                )

        elif etype in {"skill", "skill_load"}:
            skill_name = event.get("name") or event.get("skill")
            if isinstance(skill_name, str) and skill_name.strip():
                triggered_skills.append(skill_name.strip())

        elif etype == "usage":
            usage = event.get("usage") if isinstance(event.get("usage"), dict) else event
            turn_usages.append(_parse_usage_dict(usage))

        elif etype in {"result", "turn.completed"} or (
            "usage" in event and etype is None
        ):
            usage = event.get("usage")
            if isinstance(usage, dict):
                result_usage = _parse_usage_dict(usage)
            if isinstance(event.get("duration_ms"), (int, float)):
                duration_ms = int(event["duration_ms"])

    if result_usage is not None:
        inp, out, cache_read = result_usage
    else:
        inp = sum(u[0] for u in turn_usages)
        out = sum(u[1] for u in turn_usages)
        cache_read = sum(u[2] for u in turn_usages)

    return {
        "input_tokens": inp,
        "output_tokens": out,
        "cache_read_tokens": cache_read,
        "total_tokens": inp + out + cache_read,
        "tool_calls": {
            "total": sum(tool_counts.values()),
            "by_tool": tool_counts,
        },
        "triggered_skills": _dedupe_preserve_order(triggered_skills),
        "triggered_subagents": _dedupe_preserve_order(triggered_subagents),
        "duration_ms": duration_ms,
    }


def compute_skill_match_status(
    expected_skills: list[str],
    triggered_skills: list[str],
) -> str:
    """Return 'hit', 'missed', or 'unexpected' for skill trigger evaluation."""
    expected_norm = {_normalize_name(s) for s in expected_skills if s}
    triggered_norm = {_normalize_name(s) for s in triggered_skills if s}

    if expected_norm - triggered_norm:
        return "missed"
    if triggered_norm - expected_norm:
        return "unexpected"
    return "hit"


def compute_trigger_metrics(
    results: list[dict[str, Any]],
    expected_key: str,
    triggered_key: str,
) -> dict[str, float]:
    """Compute micro-averaged recall and precision across a list of task results."""
    tp = 0
    fp = 0
    fn = 0
    for row in results:
        exp = {_normalize_name(s) for s in row.get(expected_key, []) if s}
        trig = {_normalize_name(s) for s in row.get(triggered_key, []) if s}
        tp += len(exp & trig)
        fp += len(trig - exp)
        fn += len(exp - trig)

    recall = tp / (tp + fn) if (tp + fn) > 0 else 1.0
    precision = tp / (tp + fp) if (tp + fp) > 0 else 1.0
    return {"recall": recall, "precision": precision, "tp": float(tp), "fp": float(fp), "fn": float(fn)}


def summarize_mode(results: list[dict[str, Any]]) -> dict[str, Any]:
    """Compute aggregate metrics for a single mode's task results."""
    total = len(results)
    passed = sum(1 for r in results if r.get("pass"))
    pass_rate = (passed / total) if total > 0 else 0.0
    total_tokens = sum(int(r.get("total_tokens", 0)) for r in results)
    tool_totals = [int(r.get("tool_calls", {}).get("total", 0)) for r in results]
    wall_times = [float(r.get("wall_seconds", 0.0)) for r in results]

    median_tools = statistics.median(tool_totals) if tool_totals else 0.0
    median_wall = statistics.median(wall_times) if wall_times else 0.0
    total_wall = sum(wall_times)

    skill_metrics = compute_trigger_metrics(results, "expected_skills", "triggered_skills")
    subagent_metrics = compute_trigger_metrics(
        results, "expected_subagents", "triggered_subagents"
    )

    return {
        "total_tasks": total,
        "passed_tasks": passed,
        "pass_rate": pass_rate,
        "total_tokens": total_tokens,
        "median_tool_calls": median_tools,
        "median_wall_seconds": median_wall,
        "total_wall_seconds": total_wall,
        "skill_recall": skill_metrics["recall"],
        "skill_precision": skill_metrics["precision"],
        "subagent_recall": subagent_metrics["recall"],
        "subagent_precision": subagent_metrics["precision"],
    }


def render_results_markdown(
    results: list[dict[str, Any]],
    host: str,
    mode: str,
) -> str:
    """Render evaluation results to a Markdown report."""
    lines: list[str] = [
        f"# Subcore Eval Results ({host} / {mode})",
        "",
    ]

    if mode == "compare":
        with_rows = [r for r in results if r.get("mode") == "with-subcore"]
        without_rows = [r for r in results if r.get("mode") == "without-subcore"]
        with_sum = summarize_mode(with_rows)
        without_sum = summarize_mode(without_rows)

        lines.extend(
            [
                "## Comparison Summary (`with-subcore` vs `without-subcore`)",
                "",
                "| Metric | with-subcore | without-subcore |",
                "| --- | --- | --- |",
                (
                    f"| Pass Rate | {with_sum['passed_tasks']}/{with_sum['total_tasks']} "
                    f"({with_sum['pass_rate'] * 100:.1f}%) | "
                    f"{without_sum['passed_tasks']}/{without_sum['total_tasks']} "
                    f"({without_sum['pass_rate'] * 100:.1f}%) |"
                ),
                f"| Total Tokens | {with_sum['total_tokens']:,} | {without_sum['total_tokens']:,} |",
                (
                    f"| Median Tool Calls | {with_sum['median_tool_calls']:.1f} | "
                    f"{without_sum['median_tool_calls']:.1f} |"
                ),
                (
                    f"| Total Wall Time (s) | {with_sum['total_wall_seconds']:.2f} | "
                    f"{without_sum['total_wall_seconds']:.2f} |"
                ),
                (
                    f"| Median Wall Time (s) | {with_sum['median_wall_seconds']:.2f} | "
                    f"{without_sum['median_wall_seconds']:.2f} |"
                ),
                (
                    f"| Skill Trigger Recall | {with_sum['skill_recall'] * 100:.1f}% | "
                    f"{without_sum['skill_recall'] * 100:.1f}% |"
                ),
                (
                    f"| Skill Trigger Precision | {with_sum['skill_precision'] * 100:.1f}% | "
                    f"{without_sum['skill_precision'] * 100:.1f}% |"
                ),
                "",
            ]
        )
    else:
        summary = summarize_mode(results)
        lines.extend(
            [
                "## Summary",
                "",
                f"- **Pass Rate:** {summary['passed_tasks']}/{summary['total_tasks']} ({summary['pass_rate'] * 100:.1f}%)",
                f"- **Total Tokens:** {summary['total_tokens']:,}",
                f"- **Median Tool Calls:** {summary['median_tool_calls']:.1f}",
                f"- **Total Wall Time:** {summary['total_wall_seconds']:.2f}s (median {summary['median_wall_seconds']:.2f}s)",
                f"- **Skill Trigger Recall / Precision:** {summary['skill_recall'] * 100:.1f}% / {summary['skill_precision'] * 100:.1f}%",
                "",
            ]
        )

    lines.extend(
        [
            "## Per-Task Results",
            "",
            "| Task | Mode | Pass | Wall (s) | Tokens (in/out/cache/total) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |",
            "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
        ]
    )

    for r in results:
        pass_str = "PASS" if r.get("pass") else "FAIL"
        tok_str = (
            f"{r.get('input_tokens', 0)}/{r.get('output_tokens', 0)}/"
            f"{r.get('cache_read_tokens', 0)}/{r.get('total_tokens', 0)}"
        )
        tools_total = r.get("tool_calls", {}).get("total", 0)
        trig_skills = ", ".join(r.get("triggered_skills", [])) or "-"
        exp_skills = ", ".join(r.get("expected_skills", [])) or "-"
        lines.append(
            f"| {r.get('task_id')} | {r.get('mode')} | {pass_str} | "
            f"{r.get('wall_seconds', 0.0):.2f} | {tok_str} | {tools_total} | "
            f"{r.get('skill_match_status', '-')} | {trig_skills} | {exp_skills} |"
        )

    lines.append("")
    return "\n".join(lines)


def build_host_command(host: str, mode: str, prompt: str) -> list[str]:
    """Construct the headless CLI command for the specified host and mode."""
    if host == "claude-code":
        cmd = [
            "claude",
            "-p",
            prompt,
            "--output-format",
            "stream-json",
            "--verbose",
            "--dangerously-skip-permissions",
            "--no-session-persistence",
        ]
        if mode == "with-subcore":
            plugin_dir = Path.home() / ".claude/skills/subcore"
            if (plugin_dir / ".claude-plugin/plugin.json").exists():
                cmd.extend(["--plugin-dir", str(plugin_dir)])
        elif mode == "without-subcore":
            cmd.extend(
                [
                    "--strict-mcp-config",
                    "--disable-slash-commands",
                    "--settings",
                    json.dumps({"enabledPlugins": {"subcore@subcore": False, "subcore": False}}),
                ]
            )
        return cmd

    if host == "antigravity-cli":
        cmd = [
            "agy",
            "-p",
            prompt,
            "--output-format",
            "stream-json",
            "--dangerously-skip-permissions",
        ]
        if mode == "without-subcore":
            cmd.append("--disable-slash-commands")
        return cmd

    raise ValueError(f"Unsupported host for CLI command: {host}")


def _resolve_starting_repo(starting_repo: str, tasks_file: Path) -> Path:
    candidate = Path(starting_repo)
    if candidate.is_absolute() and candidate.exists():
        return candidate
    rel_to_tasks = tasks_file.resolve().parent / starting_repo
    if rel_to_tasks.exists():
        return rel_to_tasks
    rel_to_root = REPO_ROOT / starting_repo
    if rel_to_root.exists():
        return rel_to_root
    raise FileNotFoundError(f"starting_repo not found: {starting_repo}")


def _run_verifier(
    task_id: str,
    workdir: Path,
    subcore_bin: str | None,
) -> tuple[bool, Any]:
    if not DEFAULT_VERIFIER_SCRIPT.exists():
        return False, [{"name": "verifier_exists", "pass": False, "detail": f"Missing {DEFAULT_VERIFIER_SCRIPT}"}]

    cmd = [
        sys.executable,
        str(DEFAULT_VERIFIER_SCRIPT),
        "--task",
        task_id,
        "--workdir",
        str(workdir),
        "--json",
    ]
    if subcore_bin:
        cmd.extend(["--subcore", subcore_bin])

    proc = subprocess.run(
        cmd,
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
        check=False,
    )
    stdout = proc.stdout.strip()
    try:
        payload = json.loads(stdout) if stdout else {}
    except json.JSONDecodeError:
        payload = {
            "pass": proc.returncode == 0,
            "checks": [
                {
                    "name": "verifier_json",
                    "pass": False,
                    "detail": f"Invalid JSON from verifier (rc={proc.returncode}): {stdout[:300]}",
                }
            ],
        }

    passed = bool(payload.get("pass", payload.get("passed", proc.returncode == 0)))
    checks = payload.get("checks", payload.get("verifier_checks", []))
    return passed, checks


def _generate_mock_transcript(task: dict[str, Any], mode: str) -> str:
    """Produce deterministic stream-json output for mock host runs."""
    events: list[dict[str, Any]] = []
    if mode == "with-subcore":
        for skill in task.get("expected_skills", []):
            events.append(
                {
                    "type": "assistant",
                    "message": {
                        "id": f"msg_skill_{skill}",
                        "content": [
                            {"type": "tool_use", "name": "Skill", "input": {"skill": skill}}
                        ],
                    },
                }
            )
        for subagent in task.get("expected_subagents", []):
            events.append(
                {
                    "type": "assistant",
                    "message": {
                        "id": f"msg_agent_{subagent}",
                        "content": [
                            {
                                "type": "tool_use",
                                "name": "Agent",
                                "input": {"subagent_type": subagent, "prompt": "mock"},
                            }
                        ],
                    },
                }
            )
        inp, out, cache = 1200, 350, 800
    else:
        events.append(
            {
                "type": "assistant",
                "message": {
                    "id": "msg_read",
                    "content": [
                        {"type": "tool_use", "name": "Read", "input": {"file_path": "README.md"}}
                    ],
                },
            }
        )
        inp, out, cache = 2400, 500, 0

    events.append(
        {
            "type": "result",
            "subtype": "success",
            "duration_ms": 250 if mode == "with-subcore" else 400,
            "usage": {
                "input_tokens": inp,
                "output_tokens": out,
                "cache_read_input_tokens": cache,
            },
        }
    )
    return "\n".join(json.dumps(e) for e in events) + "\n"


def _is_agy_subcore_enabled() -> bool:
    """Return True if the subcore plugin is currently enabled in agy."""
    try:
        proc = subprocess.run(
            ["agy", "plugin", "list", "--json"],
            capture_output=True,
            text=True,
            timeout=30,
            check=False,
        )
    except (FileNotFoundError, subprocess.TimeoutExpired):
        return False
    if proc.returncode != 0 or not proc.stdout.strip():
        return False
    try:
        plugins = json.loads(proc.stdout)
    except json.JSONDecodeError:
        return False
    if not isinstance(plugins, list):
        return False
    return any(
        isinstance(item, dict) and item.get("name") == "subcore" and bool(item.get("enabled"))
        for item in plugins
    )


def run_single_task(
    task: dict[str, Any],
    host: str,
    mode: str,
    tasks_file: Path,
    output_dir: Path,
    subcore_bin: str | None,
) -> dict[str, Any]:
    """Execute one task in an isolated temp copy of its starting_repo and verify it."""
    task_id = str(task["id"])
    expected_skills = list(task.get("expected_skills", []))
    expected_subagents = list(task.get("expected_subagents", []))
    timeout_seconds = int(task.get("timeout_seconds", 300))

    transcript_dir = output_dir / "transcripts"
    transcript_dir.mkdir(parents=True, exist_ok=True)
    transcript_path = transcript_dir / f"{task_id}__{mode}.jsonl"

    error_msg: str | None = None
    raw_output = ""
    wall_seconds = 0.0
    passed = False
    verifier_checks: Any = []

    with tempfile.TemporaryDirectory(prefix=f"subcore_eval_{task_id}_") as tmp_root:
        workdir = Path(tmp_root) / "repo"
        try:
            src_repo = _resolve_starting_repo(str(task["starting_repo"]), tasks_file)
            shutil.copytree(src_repo, workdir)
        except Exception as exc:
            error_msg = f"Failed to prepare starting_repo: {exc}"
            workdir.mkdir(parents=True, exist_ok=True)

        if error_msg is None:
            start_t = time.monotonic()
            if host == "mock":
                raw_output = _generate_mock_transcript(task, mode)
                wall_seconds = time.monotonic() - start_t
            else:
                cmd = build_host_command(host, mode, str(task["prompt"]))
                restore_agy_subcore = False
                if host == "antigravity-cli" and mode == "without-subcore":
                    restore_agy_subcore = _is_agy_subcore_enabled()
                    if restore_agy_subcore:
                        subprocess.run(
                            ["agy", "plugin", "disable", "subcore"],
                            capture_output=True,
                            text=True,
                            timeout=30,
                            check=False,
                        )
                try:
                    proc = subprocess.run(
                        cmd,
                        cwd=str(workdir),
                        capture_output=True,
                        text=True,
                        timeout=timeout_seconds,
                        check=False,
                    )
                    raw_output = proc.stdout
                    if proc.returncode != 0 and not raw_output.strip():
                        error_msg = f"{host} exited with code {proc.returncode}: {proc.stderr.strip()[:400]}"
                except subprocess.TimeoutExpired as exc:
                    raw_output = (exc.stdout or "") if isinstance(exc.stdout, str) else ""
                    error_msg = f"Timed out after {timeout_seconds}s"
                except FileNotFoundError as exc:
                    error_msg = f"Host CLI not found: {exc}"
                finally:
                    if restore_agy_subcore:
                        subprocess.run(
                            ["agy", "plugin", "enable", "subcore"],
                            capture_output=True,
                            text=True,
                            timeout=30,
                            check=False,
                        )
                wall_seconds = time.monotonic() - start_t

        transcript_path.write_text(raw_output, encoding="utf-8")

        if host == "antigravity-cli":
            parsed = parse_agy_transcript(raw_output)
        else:
            parsed = parse_claude_transcript(raw_output)

        if error_msg is None:
            passed, verifier_checks = _run_verifier(task_id, workdir, subcore_bin)
        else:
            passed = False
            verifier_checks = [{"name": "host_execution", "pass": False, "detail": error_msg}]

    skill_status = compute_skill_match_status(expected_skills, parsed["triggered_skills"])
    return {
        "task_id": task_id,
        "category": task.get("category", ""),
        "title": task.get("title", ""),
        "host": host,
        "mode": mode,
        "pass": passed,
        "wall_seconds": round(wall_seconds, 3),
        "input_tokens": parsed["input_tokens"],
        "output_tokens": parsed["output_tokens"],
        "cache_read_tokens": parsed["cache_read_tokens"],
        "total_tokens": parsed["total_tokens"],
        "tool_calls": parsed["tool_calls"],
        "triggered_skills": parsed["triggered_skills"],
        "expected_skills": expected_skills,
        "triggered_subagents": parsed["triggered_subagents"],
        "expected_subagents": expected_subagents,
        "skill_match_status": skill_status,
        "verifier_checks": verifier_checks,
        "error": error_msg,
    }


def run_self_test() -> int:
    """Run built-in unit tests for parsers, trigger metrics, and Markdown rendering."""

    class EvalHarnessTests(unittest.TestCase):
        def test_parse_claude_stream_json(self) -> None:
            sample = "\n".join(
                [
                    json.dumps({"type": "system", "subtype": "init", "skills": ["unused-skill"]}),
                    json.dumps(
                        {
                            "type": "assistant",
                            "message": {
                                "id": "msg_1",
                                "content": [
                                    {"type": "tool_use", "name": "Skill", "input": {"skill": "rimworld-mod"}},
                                    {
                                        "type": "tool_use",
                                        "name": "Agent",
                                        "input": {"subagent_type": "research", "prompt": "find defs"},
                                    },
                                    {"type": "tool_use", "name": "Read", "input": {"file_path": "About/About.xml"}},
                                ],
                                "usage": {"input_tokens": 100, "output_tokens": 50},
                            },
                        }
                    ),
                    json.dumps(
                        {
                            "type": "result",
                            "subtype": "success",
                            "duration_ms": 1234,
                            "usage": {
                                "input_tokens": 500,
                                "output_tokens": 200,
                                "cache_read_input_tokens": 300,
                            },
                        }
                    ),
                ]
            )
            parsed = parse_claude_transcript(sample)
            self.assertEqual(parsed["input_tokens"], 500)
            self.assertEqual(parsed["output_tokens"], 200)
            self.assertEqual(parsed["cache_read_tokens"], 300)
            self.assertEqual(parsed["total_tokens"], 1000)
            self.assertEqual(parsed["tool_calls"]["total"], 3)
            self.assertEqual(parsed["tool_calls"]["by_tool"]["Skill"], 1)
            self.assertEqual(parsed["triggered_skills"], ["rimworld-mod"])
            self.assertEqual(parsed["triggered_subagents"], ["research"])
            self.assertEqual(parsed["duration_ms"], 1234)

        def test_parse_agy_stream_json(self) -> None:
            sample = "\n".join(
                [
                    json.dumps(
                        {
                            "type": "tool_call",
                            "tool": "read_file",
                            "arguments": {"Path": "/home/user/.agents/skills/harmony-patching/SKILL.md"},
                        }
                    ),
                    json.dumps(
                        {
                            "type": "item.completed",
                            "item": {
                                "type": "tool_call",
                                "name": "invoke_subagent",
                                "arguments": {"TypeName": "research", "Role": "Patch Analyst"},
                            },
                        }
                    ),
                    json.dumps(
                        {
                            "type": "result",
                            "duration_ms": 900,
                            "usage": {
                                "input_tokens": 400,
                                "output_tokens": 150,
                                "cached_input_tokens": 250,
                            },
                        }
                    ),
                ]
            )
            parsed = parse_agy_transcript(sample)
            self.assertEqual(parsed["input_tokens"], 400)
            self.assertEqual(parsed["output_tokens"], 150)
            self.assertEqual(parsed["cache_read_tokens"], 250)
            self.assertEqual(parsed["total_tokens"], 800)
            self.assertEqual(parsed["tool_calls"]["total"], 2)
            self.assertEqual(parsed["triggered_skills"], ["harmony-patching"])
            self.assertEqual(parsed["triggered_subagents"], ["research"])

        def test_skill_match_and_metrics(self) -> None:
            self.assertEqual(compute_skill_match_status(["rimworld-mod"], ["subcore:rimworld-mod"]), "hit")
            self.assertEqual(compute_skill_match_status(["rimworld-mod", "xml-defs"], ["rimworld-mod"]), "missed")
            self.assertEqual(compute_skill_match_status([], ["rimworld-mod"]), "unexpected")

            rows = [
                {
                    "expected_skills": ["a", "b"],
                    "triggered_skills": ["a"],
                    "expected_subagents": ["research"],
                    "triggered_subagents": ["research"],
                },
                {
                    "expected_skills": ["c"],
                    "triggered_skills": ["c", "d"],
                    "expected_subagents": [],
                    "triggered_subagents": [],
                },
            ]
            metrics = compute_trigger_metrics(rows, "expected_skills", "triggered_skills")
            self.assertAlmostEqual(metrics["recall"], 2 / 3)
            self.assertAlmostEqual(metrics["precision"], 2 / 3)

        def test_render_compare_markdown(self) -> None:
            rows = [
                {
                    "task_id": "t1",
                    "mode": "with-subcore",
                    "pass": True,
                    "wall_seconds": 1.5,
                    "input_tokens": 100,
                    "output_tokens": 50,
                    "cache_read_tokens": 200,
                    "total_tokens": 350,
                    "tool_calls": {"total": 4, "by_tool": {"Read": 4}},
                    "triggered_skills": ["rimworld-mod"],
                    "expected_skills": ["rimworld-mod"],
                    "triggered_subagents": [],
                    "expected_subagents": [],
                    "skill_match_status": "hit",
                },
                {
                    "task_id": "t1",
                    "mode": "without-subcore",
                    "pass": False,
                    "wall_seconds": 3.0,
                    "input_tokens": 400,
                    "output_tokens": 100,
                    "cache_read_tokens": 0,
                    "total_tokens": 500,
                    "tool_calls": {"total": 10, "by_tool": {"Read": 10}},
                    "triggered_skills": [],
                    "expected_skills": ["rimworld-mod"],
                    "triggered_subagents": [],
                    "expected_subagents": [],
                    "skill_match_status": "missed",
                },
            ]
            md = render_results_markdown(rows, "claude-code", "compare")
            self.assertIn("Comparison Summary", md)
            self.assertIn("1/1 (100.0%)", md)
            self.assertIn("0/1 (0.0%)", md)
            self.assertIn("350", md)
            self.assertIn("500", md)
            self.assertIn("| t1 | with-subcore | PASS |", md)
            self.assertIn("| t1 | without-subcore | FAIL |", md)

        def test_build_host_command_without_subcore(self) -> None:
            claude_cmd = build_host_command("claude-code", "without-subcore", "hello")
            self.assertIn("--strict-mcp-config", claude_cmd)
            self.assertIn("--disable-slash-commands", claude_cmd)
            agy_cmd = build_host_command("antigravity-cli", "without-subcore", "hello")
            self.assertIn("--disable-slash-commands", agy_cmd)
            self.assertNotIn("--plugin-dir", agy_cmd)
            self.assertNotIn("--settings", agy_cmd)

        def test_build_host_command_with_subcore_plugin_dir(self) -> None:
            from unittest import mock

            with tempfile.TemporaryDirectory() as tmp:
                home = Path(tmp)
                plugin_dir = home / ".claude/skills/subcore"
                (plugin_dir / ".claude-plugin").mkdir(parents=True)
                (plugin_dir / ".claude-plugin/plugin.json").write_text("{}", encoding="utf-8")
                with mock.patch.object(Path, "home", return_value=home):
                    claude_cmd = build_host_command("claude-code", "with-subcore", "hello")
                    agy_cmd = build_host_command("antigravity-cli", "with-subcore", "hello")
                self.assertIn("--plugin-dir", claude_cmd)
                idx = claude_cmd.index("--plugin-dir")
                self.assertEqual(claude_cmd[idx + 1], str(plugin_dir))
                self.assertNotIn("--plugin-dir", agy_cmd)
                self.assertNotIn("--settings", agy_cmd)

    suite = unittest.defaultTestLoader.loadTestsFromTestCase(EvalHarnessTests)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    return 0 if result.wasSuccessful() else 1


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run Subcore headless CLI evaluations across hosts and modes."
    )
    parser.add_argument(
        "--host",
        choices=["claude-code", "antigravity-cli", "mock"],
        default="claude-code",
        help="Target agent CLI host (default: claude-code).",
    )
    parser.add_argument(
        "--mode",
        choices=["with-subcore", "without-subcore", "compare"],
        default="with-subcore",
        help="Evaluation mode (default: with-subcore).",
    )
    parser.add_argument(
        "--tasks",
        default=None,
        help="Comma-separated list of task IDs to run (defaults to all tasks).",
    )
    parser.add_argument(
        "--tasks-file",
        default=str(DEFAULT_TASKS_FILE),
        help="Path to tasks.json (default: evals/tasks.json).",
    )
    parser.add_argument(
        "--output-dir",
        default=None,
        help="Directory for results.json, results.md, and transcripts (default: evals/results/<timestamp>).",
    )
    parser.add_argument(
        "--subcore-bin",
        default=None,
        help="Optional path to subcore CLI binary passed to verifier.",
    )
    parser.add_argument(
        "--max-parallel",
        type=int,
        default=1,
        help="Maximum parallel task executions (default: 1).",
    )
    parser.add_argument(
        "--self-test",
        action="store_true",
        help="Run built-in unit tests and exit.",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    if args.self_test:
        return run_self_test()

    tasks_file = Path(args.tasks_file)
    if not tasks_file.exists():
        print(f"Error: tasks file not found: {tasks_file}", file=sys.stderr)
        return 2

    payload = json.loads(tasks_file.read_text(encoding="utf-8"))
    tasks: list[dict[str, Any]] = list(payload.get("tasks", []))

    if args.tasks:
        selected = {t.strip() for t in args.tasks.split(",") if t.strip()}
        tasks = [t for t in tasks if str(t.get("id")) in selected]
        missing = selected - {str(t.get("id")) for t in tasks}
        if missing:
            print(f"Error: unknown task ID(s): {', '.join(sorted(missing))}", file=sys.stderr)
            return 2

    if not tasks:
        print("Error: no tasks selected.", file=sys.stderr)
        return 2

    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output_dir = Path(args.output_dir) if args.output_dir else (REPO_ROOT / "evals" / "results" / timestamp)
    output_dir.mkdir(parents=True, exist_ok=True)

    modes = ["with-subcore", "without-subcore"] if args.mode == "compare" else [args.mode]
    jobs = [(task, m) for task in tasks for m in modes]

    results: list[dict[str, Any]] = []
    max_workers = max(1, args.max_parallel)
    if max_workers == 1:
        for task, m in jobs:
            results.append(
                run_single_task(task, args.host, m, tasks_file, output_dir, args.subcore_bin)
            )
    else:
        with concurrent.futures.ThreadPoolExecutor(max_workers=max_workers) as pool:
            future_map = {
                pool.submit(
                    run_single_task, task, args.host, m, tasks_file, output_dir, args.subcore_bin
                ): (idx, task["id"], m)
                for idx, (task, m) in enumerate(jobs)
            }
            ordered: dict[int, dict[str, Any]] = {}
            for fut in concurrent.futures.as_completed(future_map):
                idx, _, _ = future_map[fut]
                ordered[idx] = fut.result()
            results = [ordered[i] for i in range(len(jobs))]

    results_json_path = output_dir / "results.json"
    results_md_path = output_dir / "results.md"

    report_payload = {
        "schema_version": 1,
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "host": args.host,
        "mode": args.mode,
        "results": results,
    }
    results_json_path.write_text(json.dumps(report_payload, indent=2) + "\n", encoding="utf-8")

    md_text = render_results_markdown(results, args.host, args.mode)
    results_md_path.write_text(md_text, encoding="utf-8")

    print(f"Wrote {results_json_path}")
    print(f"Wrote {results_md_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
