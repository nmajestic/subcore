# Changelog

All notable changes to Subcore are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-14

First public Linux x86_64 release for RimWorld 1.7 (Waylith), consolidating milestones `v0.1.0` through `v1.0.0`.

### Added

- **Installer, Updater & Diagnostics (`v0.1.0`, `v1.0.0`):** Single-command Linux installer (`scripts/install.sh`) with checksum verification, self-contained `subcore` / `subcore-mcp` binaries, bundled `Subcore.Link` mod (`link/`), `subcore update` self-updater, and `subcore doctor` environment diagnostics.
- **Dev Loop & Log Scrubber (`v0.2.0`):** `subcore build`, `subcore launch`, `subcore test`, and `subcore logs` with automatic `Player.log` scrubbing, error bucketing, and mod-load diagnostics.
- **4-Host Plugin & MCP Integration (`v0.3.0`):** `subcore install` host registration for Claude Code, Claude Desktop (Code tab and Chat tab), Antigravity App, and Antigravity CLI (`agy`), alongside the `subcore-mcp` server.
- **IL Symbol Graph Index (`v0.4.0`):** SQLite-backed RimWorld assembly symbol graph (`subcore index`, `subcore inspect`, `subcore decompile`) with local on-demand `ICSharpCode.Decompiler` support outside the repository.
- **XML Def & XPath Patch Validator (`v0.5.0`):** `subcore validate` for RimWorld XML defs, inheritance resolution, cross-reference checks, and XPath patch simulation.
- **Harmony 3.0 Tooling & Transpiler Dry-Run (`v0.6.0`):** Harmony 3.0 (`Lib.Harmony` `3.0.0-rc.11`) patch inspection, conflict detection, and IL transpiler dry-run verification.
- **Subcore Link Live RPC & Hot Reload (`v0.7.0`):** In-process `Subcore.Link` JSON-RPC bridge over Unix domain sockets (`subcore link`), fast scenario runner (`sim.setup`, `sim.advance`), in-engine visual capture (`render.capture`), and XML, texture, and C# Edit-and-Continue hot reload.
- **Cross-Build Diff, Scaffold, Adopt, Lint, Docs & Publish Prep (`v0.8.0`, `v0.9.0`):**
  - Cross-build RimWorld diff and mod impact analyzer (`subcore diff`, `subcore impact`).
  - Mod scaffolding and existing-mod adoption (`subcore init`, `subcore adopt`).
  - Mod and asset archive linter (`subcore lint`) and Starlight mod documentation generator (`subcore docs`).
  - Deterministic Steam Workshop release preparation (`subcore publish`) with manual upload checklist.
- **Skills, Specialist Subagents & Eval Suite (`v0.9.0`, `v1.0.0`):** 24 RimWorld modding skills, 7 specialist subagents, and a 15-task modding evaluation suite with headless CLI harness and GUI host runbook.
- **Licensing, Safety & Release Governance (`v1.0.0`):** MIT License, full git-history IP and untrusted-mod safety audit, GitHub issue forms, and public documentation (`docs/`).
