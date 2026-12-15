# Subcore

**Local-first Linux CLI, MCP server, and companion `Subcore.Link` mod for RimWorld 1.7 (Waylith / .NET 10 / Harmony 3.0) modding with AI coding agents.**

Subcore gives AI coding agents structured access to your local RimWorld 1.7 install—an IL-derived C# symbol graph, vanilla/DLC XML `Def` index, Harmony 3.0 conflict checks, deterministic seeded scenarios, isolated test launches, and an in-game `Subcore.Link` bridge—without ever shipping game assemblies or decompiled code.

---

## Quick Start

Install the latest release (`subcore`, `subcore-mcp`, and `Subcore.Link`) and register detected AI hosts in one line:

```bash
curl -fsSL https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.sh | bash
```

Ensure `~/.local/bin` is on your `PATH`, then verify your environment and run the full mod loop:

```bash
# 1. Check RimWorld 1.7 install, .NET 10, Vulkan/headless mode, and host plugins
subcore doctor

# 2. Scaffold a new RimWorld 1.7 mod
subcore new "Trail Rations" --template xml --author YourName
cd trail-rations

# 3. Validate XML/packaging, deploy to an isolated profile, and launch RimWorld
subcore lint
subcore deploy --launch

# 4. Inspect live game state or run a deterministic scenario
subcore link overview
subcore scenario run
```

See [docs/install.md](docs/install.md) for offline tarball/checksum installs and [docs/first-mod.md](docs/first-mod.md) for a step-by-step walkthrough.

---

## Supported Linux Hosts & Distros

Subcore targets **Linux `x86_64`** (verified on Ubuntu/Debian and Arch Linux). Run `subcore install` after adding a host, then restart it:

| Host | Linux Packaging | Integration Surface | Modding Mode |
| --- | --- | --- | --- |
| **Claude Code** | Native CLI | `~/.claude/skills/subcore/` (`.mcp.json`, skills, `/subcore:test`, subagents) | **Full modding mode** |
| **Claude Desktop (Code tab)** | `.deb` (Ubuntu/Debian), AUR / AppImage (Arch) | Reuses `~/.claude/skills/subcore/` native plugin | **Full modding mode** (recommended) |
| **Claude Desktop (Chat tab)** | `.deb`, AUR / AppImage | `claude_desktop_config.json` (`mcpServers.subcore` + MCP Prompts) | **Inspect & launch-only** unless paired with a filesystem MCP |
| **Antigravity App** | Official `.tar.gz` or AUR | `~/.gemini/config/plugins/subcore/` (`mcp_config.json`, `AGENTS.md`, skills, subagents) | **Full modding mode** |
| **Antigravity CLI (`agy`)** | Native CLI | Shares `~/.gemini/config/plugins/subcore/` with Antigravity App | **Full modding mode** |
| **T3 Code (`t3-code`)** | Official CLI/App, AUR, AppImage (plus Windows) | `userdata/settings.json` (`mcpServers.subcore`) + synced skills/rules/subagents across `antigravity`, `claudeAgent`, and `codex` (optional `--t3` `t3.json` preset) | **Full modding mode** |

> **Note:** Claude Desktop's **Cowork** mode is unsupported because it runs inside a QEMU/KVM VM boundary without access to your host RimWorld install or GPU.

---

## Measured Impact (Evals & Token Budget)

### Live Coding Agent Evals (Claude Code)

Measured across `claude-s1`, `claude-s2`, and `claude-s3` compare runs (`with-subcore` vs. `without-subcore`):

- **Completed tasks:** `with-subcore` passed **8/10 raw (9/10 with `Common/Languages/` path fix)** vs. **6/10** for `without-subcore`.
- **Skill trigger precision:** **100%** across all shards (zero false-positive skill triggers).
- **Harmony token savings:** **11–14% fewer total tokens** on Harmony tasks (`06-harmony-postfix`: 313,095 vs. 362,438; `07-harmony-transpiler`: 322,769 vs. 362,611) with faster wall times.
- **Tasks unlocked:** `01-beginner-food-item`, `08-debug-broken-mod`, and `15-perf-audit` passed with Subcore where the baseline timed out or failed.
- **Scope caveat:** 5 of the 15 suite tasks (`03`, `04`, `05`, `09`, `10`) hit Anthropic's 7-day quota limit during the run and are excluded from the 10 completed tasks above; Antigravity CLI, T3 Code (`--host t3-code`), and GUI evaluation runs remain tracked in [evals/README.md](evals/README.md).

### MCP Session Footprint & Symbol Graph Efficiency

Measured against `subcore-mcp` v1.0.0 ([docs/research/eng-996-token-budget.md](docs/research/eng-996-token-budget.md)):

- **14 MCP tools:** **13,428 bytes (~3,357 tokens)**
- **8 MCP prompts:** **2,551 bytes (~638 tokens)**
- **Server instructions:** **1,001 bytes (~251 tokens)**
- **Plugin knowledge:** **24 skills + 7 specialist subagents** (with 12 lazy reference files); only ~6,017–6,578 tokens are loaded at session start (~3.0–3.3% of a 200K context), keeping **78.5% (88,395 bytes)** lazy-loaded on demand.
- **Symbol graph speedup:** On the 5-question RimWorld 1.7 benchmark ([docs/research/eng-957-index-benchmarks.md](docs/research/eng-957-index-benchmarks.md)), `subcore_src` used **41.4% fewer total tokens** and ran **5.34x faster** (33.6 s vs. 179.6 s) than plain grep/read over decompiled `.cs` files.

---

## Autonomy, Safety & Permissions

Out of the box, `subcore-mcp` can autonomously run `dotnet build` / `test` / `format`, edit mod files, deploy mods to isolated test profiles, launch RimWorld 1.7, and execute live `Subcore.Link` actions. You can tighten permissions or rely on Subcore's built-in boundaries at any time:

- **MCP Tool Annotations:** Every tool declares `readOnlyHint` and `destructiveHint` (`subcore_status`, `subcore_log`, `subcore_src`, `subcore_def`, `subcore_verify`, and `subcore_harmony` are read-only; mutating tools like `subcore_dev` and `subcore_config` can be gated behind host approval prompts).
- **`ProjectsDir` Boundary Enforcement:** Autonomous mod operations validate target paths against your configured `projects_dir` (with `ignore_projects` exclusions in `~/.config/subcore/config.json`) and permit linked git worktrees (such as `~/.t3/worktrees/<repo>/<branch>/`) only when verified bidirectional `.git` pointers resolve back to an allowed repo inside `projects_dir`.
- **User-Only Slash Commands:** High-impact workflows (`/adopt`, `/publish`) require explicit user invocation and cannot be triggered autonomously by the agent.
- **User-Only Link Sockets:** `Subcore.Link` is inert unless `SUBCORE_LINK=1` and `SUBCORE_LINK_SOCKET` are set by `subcore launch`, and binds Unix domain sockets under `0700` directories with `0600` socket permissions.
- **Backup-Before-Edit & Isolated Profiles:** `subcore install` and `uninstall` create timestamped `.bak.<timestamp>` backups of host config files (such as `claude_desktop_config.json`), while test launches use isolated `ModsConfig.xml` and `Prefs.xml` profile directories.
- **Manual-Only Steam Workshop Uploads:** `subcore publish` validates metadata, updates changelogs, and builds a deterministic release zip with a manual upload checklist—Subcore never stores Steam credentials or uploads automatically.

Full details are in [docs/security-and-autonomy.md](docs/security-and-autonomy.md).

---

## Documentation

- [Installation & Host Setup](docs/install.md) — One-line installer, tarball verification, host setup, and Vulkan/headless notes
- [Your First RimWorld 1.7 Mod](docs/first-mod.md) — End-to-end XML mod tutorial using `subcore def`, `lint`, and `link`
- [CLI & MCP Reference](docs/reference.md) — Complete command, flag, and MCP tool/action reference
- [Deterministic Scenarios](docs/scenarios.md) — Seeded scenario format and automated regression testing
- [Configuration](docs/config.md) — Paths, test profiles, `subcore.json`, and environment overrides
- [Security & Autonomy](docs/security-and-autonomy.md) — Permission controls, Link socket isolation, and workspace safety
- [Architecture](docs/architecture.md) — Solution layout, symbol graph, `Subcore.Link`, and MCP server design
- [Evaluation Suite](evals/README.md) — Automated compare harness and GUI host evaluation runbooks
- [Contributing](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) · [License](LICENSE)

---

## Known Gaps (v1.0.0)

- **Platform support:** Linux `x86_64` only (Windows and macOS are not supported in v1.0.0).
- **Windowed capture:** Full-frame `capture screen` and `capture map` require `--window visible`; `capture def` works in `--window hidden`.
- **Manual Workshop uploads:** Steam Workshop publishing is intentionally manual via `subcore publish` checklist.
- **Claude Desktop Chat tab:** Inspect/launch-only unless paired with a filesystem MCP server (use the **Code** tab for full modding).
- **Pending verification runs:** Antigravity CLI/GUI live eval runs and fresh zero-`.NET` VM install runs are still pending full matrix completion.

---

## License & Disclaimer

Licensed under the [MIT License](LICENSE).

RimWorld is a trademark of Ludeon Studios. Subcore is an independent community development tool and is not endorsed by, affiliated with, or sponsored by Ludeon Studios. Subcore does not distribute any RimWorld assemblies, decompiled code, or game assets.
