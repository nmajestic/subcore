#!/usr/bin/env python3
"""Generate docs/reference.md from the live subcore CLI and subcore-mcp server."""

from __future__ import annotations

import argparse
import difflib
import json
import os
import re
import subprocess
import sys
import tempfile
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

GLOBAL_OPTIONS = {
    "-?, -h, --help",
    "--version",
    "--json",
    "--game-dir <folder>",
    "--mods-dir <folder>",
    "--projects-dir <folder>",
}


@dataclass
class HelpEntry:
    name: str
    description: str


@dataclass
class CliCommandDoc:
    path: list[str]
    usage: str
    description: str
    arguments: list[HelpEntry] = field(default_factory=list)
    options: list[HelpEntry] = field(default_factory=list)
    subcommands: list[CliCommandDoc] = field(default_factory=list)


def _collapse_ws(text: str) -> str:
    return " ".join(text.split())


def _md_cell(text: str) -> str:
    return _collapse_ws(text).replace("|", "\\|")


def _parse_entries(lines: list[str]) -> list[HelpEntry]:
    entries: list[HelpEntry] = []
    for raw in lines:
        if not raw.strip():
            continue
        if raw.startswith("  ") and len(raw) > 2 and raw[2] != " ":
            parts = re.split(r"\s{2,}", raw[2:].strip(), maxsplit=1)
            name = parts[0]
            desc = parts[1].strip() if len(parts) > 1 else ""
            entries.append(HelpEntry(name=name, description=desc))
        elif raw.startswith("   ") and entries:
            cont = raw.strip()
            if entries[-1].description:
                entries[-1].description = f"{entries[-1].description} {cont}"
            else:
                entries[-1].description = cont
    return entries


def parse_help(subcore_bin: str, cmd_path: list[str], depth: int = 0, max_depth: int = 2) -> CliCommandDoc:
    proc = subprocess.run(
        [subcore_bin, *cmd_path, "--help"],
        capture_output=True,
        text=True,
        check=True,
    )
    sections: dict[str, list[str]] = {}
    current: str | None = None
    for line in proc.stdout.splitlines():
        if line and not line.startswith(" ") and line.endswith(":"):
            current = line[:-1]
            sections[current] = []
        elif current is not None:
            sections[current].append(line)

    description = _collapse_ws(" ".join(sections.get("Description", [])))
    usage = _collapse_ws(" ".join(sections.get("Usage", [])))
    arguments = _parse_entries(sections.get("Arguments", []))
    options = _parse_entries(sections.get("Options", []))
    if cmd_path:
        options = [opt for opt in options if opt.name not in GLOBAL_OPTIONS]

    subcommands: list[CliCommandDoc] = []
    if depth < max_depth:
        for entry in _parse_entries(sections.get("Commands", [])):
            sub_name = entry.name.split()[0]
            subcommands.append(parse_help(subcore_bin, [*cmd_path, sub_name], depth + 1, max_depth))

    return CliCommandDoc(
        path=cmd_path,
        usage=usage,
        description=description,
        arguments=arguments,
        options=options,
        subcommands=subcommands,
    )


def query_mcp(mcp_dll: str) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    with tempfile.TemporaryDirectory() as tmpdir:
        runtime_dir = os.path.join(tmpdir, "runtime")
        os.makedirs(runtime_dir, exist_ok=True)
        env = {
            "PATH": os.environ.get("PATH", "/usr/bin:/bin"),
            "HOME": tmpdir,
            "XDG_CONFIG_HOME": os.path.join(tmpdir, "config"),
            "XDG_CACHE_HOME": os.path.join(tmpdir, "cache"),
            "XDG_RUNTIME_DIR": runtime_dir,
        }
        if "DOTNET_ROOT" in os.environ:
            env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]

        proc = subprocess.Popen(
            ["dotnet", mcp_dll],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            env=env,
            text=True,
        )
        assert proc.stdin is not None and proc.stdout is not None

        def send(payload: dict[str, Any]) -> None:
            proc.stdin.write(json.dumps(payload) + "\n")
            proc.stdin.flush()

        def recv(expected_id: int) -> dict[str, Any]:
            while True:
                line = proc.stdout.readline()
                if not line:
                    stderr = proc.stderr.read() if proc.stderr else ""
                    raise RuntimeError(f"MCP server closed stdout unexpectedly. stderr: {stderr}")
                msg = json.loads(line)
                if msg.get("id") == expected_id:
                    if "error" in msg:
                        raise RuntimeError(f"MCP error for id={expected_id}: {msg['error']}")
                    return msg

        try:
            send(
                {
                    "jsonrpc": "2.0",
                    "id": 1,
                    "method": "initialize",
                    "params": {
                        "protocolVersion": "2024-11-05",
                        "capabilities": {},
                        "clientInfo": {"name": "subcore-docgen", "version": "1.0"},
                    },
                }
            )
            recv(1)
            send({"jsonrpc": "2.0", "method": "notifications/initialized"})

            send({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
            tools_res = recv(2)

            send({"jsonrpc": "2.0", "id": 3, "method": "prompts/list"})
            prompts_res = recv(3)
        finally:
            proc.stdin.close()
            proc.wait(timeout=10)

        tools = sorted(tools_res["result"]["tools"], key=lambda t: t["name"])
        prompts = sorted(prompts_res["result"]["prompts"], key=lambda p: p["name"])
        return tools, prompts


def _format_schema_type(prop: dict[str, Any]) -> str:
    raw_type = prop.get("type", "any")
    if isinstance(raw_type, list):
        return " | ".join(str(t) for t in raw_type)
    return str(raw_type)


def _render_cli_command(cmd: CliCommandDoc, heading_level: int, lines: list[str]) -> None:
    title = " ".join(["subcore", *cmd.path])
    lines.append(f"{'#' * heading_level} `{title}`")
    lines.append("")
    if cmd.description:
        lines.append(cmd.description)
        lines.append("")
    if cmd.usage:
        lines.append(f"**Usage:** `{cmd.usage}`")
        lines.append("")

    if cmd.arguments:
        lines.append("| Argument | Description |")
        lines.append("| --- | --- |")
        for arg in cmd.arguments:
            lines.append(f"| `{_md_cell(arg.name)}` | {_md_cell(arg.description)} |")
        lines.append("")

    if cmd.options:
        label = "Global Options" if not cmd.path else "Options"
        lines.append(f"**{label}:**")
        lines.append("")
        lines.append("| Option | Description |")
        lines.append("| --- | --- |")
        for opt in cmd.options:
            lines.append(f"| `{_md_cell(opt.name)}` | {_md_cell(opt.description)} |")
        lines.append("")

    for sub in cmd.subcommands:
        _render_cli_command(sub, min(heading_level + 1, 5), lines)


def render_markdown(cli_root: CliCommandDoc, tools: list[dict[str, Any]], prompts: list[dict[str, Any]]) -> str:
    lines: list[str] = [
        "<!-- Generated by scripts/gen-reference-docs.py. Do not edit manually. -->",
        "",
        "# Subcore CLI & MCP Reference",
        "",
        "This reference is generated directly from the compiled `subcore` CLI (`--help`) and `subcore-mcp` server (`tools/list`, `prompts/list`).",
        "",
        "## Table of Contents",
        "",
        "- [CLI Commands](#cli-commands)",
        f"- [MCP Tools ({len(tools)})](#mcp-tools)",
        f"- [MCP Prompts ({len(prompts)})](#mcp-prompts)",
        "",
        "---",
        "",
        "## CLI Commands",
        "",
    ]

    _render_cli_command(cli_root, 3, lines)

    lines.extend(
        [
            "---",
            "",
            "## MCP Tools",
            "",
        ]
    )

    for tool in tools:
        name = tool["name"]
        desc = _collapse_ws(tool.get("description", ""))
        ann = tool.get("annotations", {})
        ro = str(bool(ann.get("readOnlyHint", False))).lower()
        dest = str(bool(ann.get("destructiveHint", False))).lower()
        idem = str(bool(ann.get("idempotentHint", False))).lower()

        lines.append(f"### `{name}`")
        lines.append("")
        if desc:
            lines.append(desc)
            lines.append("")
        lines.append(
            f"**Annotations:** `readOnlyHint={ro}`, `destructiveHint={dest}`, `idempotentHint={idem}`"
        )
        lines.append("")

        schema = tool.get("inputSchema", {})
        props = schema.get("properties", {})
        required = set(schema.get("required", []))
        if props:
            lines.append("| Parameter | Type | Required | Default | Description |")
            lines.append("| --- | --- | --- | --- | --- |")
            for pname, pschema in props.items():
                ptype = _format_schema_type(pschema)
                preq = "yes" if pname in required else "no"
                pdefault = f"`{json.dumps(pschema['default'])}`" if "default" in pschema else "-"
                pdesc = _md_cell(pschema.get("description", ""))
                lines.append(f"| `{pname}` | `{ptype}` | {preq} | {pdefault} | {pdesc} |")
            lines.append("")
        else:
            lines.append("_No parameters._")
            lines.append("")

    lines.extend(
        [
            "---",
            "",
            "## MCP Prompts",
            "",
        ]
    )

    for prompt in prompts:
        name = prompt["name"]
        desc = _collapse_ws(prompt.get("description", ""))
        args = prompt.get("arguments", [])

        lines.append(f"### `{name}`")
        lines.append("")
        if desc:
            lines.append(desc)
            lines.append("")
        if args:
            lines.append("| Argument | Required | Description |")
            lines.append("| --- | --- | --- |")
            for arg in args:
                aname = arg["name"]
                areq = "yes" if arg.get("required", False) else "no"
                adesc = _md_cell(arg.get("description", ""))
                lines.append(f"| `{aname}` | {areq} | {adesc} |")
            lines.append("")
        else:
            lines.append("_No arguments._")
            lines.append("")

    return "\n".join(lines).rstrip() + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate docs/reference.md from live subcore and subcore-mcp.")
    parser.add_argument(
        "--subcore-bin",
        default="src/Subcore.Cli/bin/Release/net10.0/subcore",
        help="Path to the compiled subcore CLI executable.",
    )
    parser.add_argument(
        "--mcp-dll",
        default="src/Subcore.Mcp/bin/Release/net10.0/subcore-mcp.dll",
        help="Path to the compiled subcore-mcp.dll.",
    )
    parser.add_argument(
        "--output",
        default="docs/reference.md",
        help="Output Markdown file path.",
    )
    parser.add_argument(
        "--check",
        action="store_true",
        help="Check if --output is up to date without modifying it.",
    )
    args = parser.parse_args()

    cli_root = parse_help(args.subcore_bin, [])
    tools, prompts = query_mcp(args.mcp_dll)
    generated = render_markdown(cli_root, tools, prompts)

    out_path = Path(args.output)
    if args.check:
        if not out_path.exists():
            print(f"ERROR: {out_path} does not exist. Run scripts/gen-reference-docs.py to generate it.", file=sys.stderr)
            return 1
        existing = out_path.read_text(encoding="utf-8")
        if existing != generated:
            diff = difflib.unified_diff(
                existing.splitlines(keepends=True),
                generated.splitlines(keepends=True),
                fromfile=str(out_path),
                tofile="generated",
            )
            print(f"ERROR: {out_path} is out of date. Run scripts/gen-reference-docs.py to regenerate.", file=sys.stderr)
            sys.stderr.writelines(diff)
            return 1
        return 0

    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("w", encoding="utf-8", newline="\n") as f:
        f.write(generated)
    print(f"Generated {out_path} ({len(cli_root.subcommands)} CLI commands, {len(tools)} MCP tools, {len(prompts)} MCP prompts).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
