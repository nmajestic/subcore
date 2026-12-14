# ENG-996: Full v1.0.0 Token Budget Audit

Measured on 2026-12-14 against `Subcore` v1.0.0 (`tests/Subcore.Tests/McpToolTests.cs` -> `Schema_and_instructions_stay_within_token_budget` over real `StdioClientTransport` against `subcore-mcp.dll`, plus exact UTF-8 byte & line counts of `src/Subcore.Core/Hosts/Content/` and `src/Subcore.Core/Hosts/PluginBundle.cs`).

Token estimate uses `ceil(utf8_bytes / 4)` (`(bytes + 3) / 4`), matching `McpToolTests.cs`.

---

## 1. Executive Summary & Budget Compliance

| Budget Target | Measured (v1.0.0) | Target Limit | Headroom | Status |
| --- | ---: | ---: | ---: | --- |
| **MCP Tools array** (`ListToolsAsync`, 14 tools) | **13,428 B** (~3,357 tok) | `< 14,500 B` (`< 3,625 tok`) | 1,072 B (7.4%) | **PASS** |
| **MCP Prompts array** (`ListPromptsAsync`, 8 prompts) | **2,551 B** (~638 tok) | - | - | **PASS** |
| **Server Instructions** (`SubcoreServer.Instructions`) | **1,001 B** (~251 tok) | `< 1,400 B` (`< 350 tok`) | 399 B (28.5%) | **PASS** |
| **Combined MCP Protocol Surface** | **16,980 B** (~4,245 tok) | - | - | **PASS** |
| **Max Skill Body Lines** (24 skills) | **27 lines** (`new`) | `< 45 lines` | 18 lines (40.0%) | **PASS** |
| **Always-Loaded Session Overhead** (Antigravity / Claude Code) | **24,162 B** (~6,041 tok) / **24,066 B** (~6,017 tok) | - | ~3.0% of 200K ctx | **PASS** |

> **Key finding:** All 14 MCP tools, 8 prompts, `SubcoreServer.Instructions`, `AGENTS.md`, 24 skills, 12 lazy references, and 7 specialist subagents stay comfortably within every v1.0.0 budget limit. Lazy loading keeps **88,395 B (~22,099 tokens)** — **78.5%** of the plugin's markdown knowledge — out of the initial session context.

---

## 2. MCP Server Surface (14 Tools, 8 Prompts, Instructions)

Measured via:

```bash
dotnet test -c Release --filter "FullyQualifiedName~Schema_and_instructions_stay_within_token_budget" --logger "console;verbosity=detailed"
```

### 2.1 MCP Tools (14 Tools)

| # | Tool Name | UTF-8 Bytes | Est. Tokens | Share of Tools Array | Notes |
| ---: | --- | ---: | ---: | ---: | --- |
| 1 | `subcore_dev` | 1,556 | 389 | 11.6% | **Largest tool**; multiplexes `check`, `build`, `test`, `deploy`, `launch`, `stop` |
| 2 | `subcore_harmony` | 1,227 | 307 | 9.1% | **2nd largest**; Harmony 3.0 `il`, `patch_new`, `patch_check`, `conflicts`, `transpile_match` |
| 3 | `subcore_link_act` | 1,200 | 300 | 8.9% | **3rd largest**; live game actions & XML hot reload |
| 4 | `subcore_src` | 1,193 | 299 | 8.9% | Symbol graph & decompiled source (`search`, `type`, `callers`, `callees`, `refs`, `overrides`, `subtypes`, `source`) |
| 5 | `subcore_project` | 1,043 | 261 | 7.8% | `new`, `adopt`, `docs_sync`, `publish` |
| 6 | `subcore_def` | 999 | 250 | 7.4% | XML def lookup, inheritance, C# field usage, `check` |
| 7 | `subcore_capture` | 995 | 249 | 7.4% | Headless / live PNG screenshot capture |
| 8 | `subcore_config` | 901 | 226 | 6.7% | Paths, profiles, and game/host configuration |
| 9 | `subcore_link_read` | 893 | 224 | 6.7% | Read-only live RimWorld state inspection |
| 10 | `subcore_scenario` | 812 | 203 | 6.0% | Deterministic seeded scenario `validate` and `run` |
| 11 | `subcore_diff` | 751 | 188 | 5.6% | Cross-build `builds`, `impact`, `code`, `defs` |
| 12 | `subcore_verify` | 721 | 181 | 5.4% | `patch_test`, `lint`, `docs_check` |
| 13 | `subcore_log` | 613 | 154 | 4.6% | Compact log summary + `entry_id` drilldown |
| 14 | `subcore_status` | 509 | 128 | 3.8% | **Smallest tool**; async `op_id` polling & game status |
| - | **Sum of individual tools** | **13,413** | **3,354** | - | Average: **958 B** (~240 tokens) per tool |
| - | **Tools array total (`ListToolsAsync`)** | **13,428** | **3,357** | **100.0%** | Includes 15 B JSON array framing (`[` `]` + 13 commas); limit `< 14,500 B` |

### 2.2 MCP Prompts (8 Prompts) & Server Instructions

`src/Subcore.Mcp/Prompts/SubcorePrompts.cs` exposes 8 slash-command prompts (`test`, `scenario`, `new`, `adopt`, `docs`, `migrate`, `publish`, `tutorial`):

| Component | UTF-8 Bytes | Est. Tokens | Budget Limit | Notes |
| --- | ---: | ---: | ---: | --- |
| **Prompts array total (`ListPromptsAsync`)** | **2,551** | **638** | - | Average ~319 B (~80 tok) per prompt metadata entry |
| **Server instructions (`SubcoreServer.Instructions`)** | **1,001** | **251** | `< 1,400 B` | Compact routing table + 3 core rules |
| **Combined MCP protocol total** | **16,980** | **4,245** | - | Tools (13,428 B) + Prompts (2,551 B) + Instructions (1,001 B) |

---

## 3. Plugin Rules, Skills, References & Subagents

### 3.1 Always-Loaded Rules (`AGENTS.md`)

| File | Lines | UTF-8 Bytes | Est. Tokens | Loading Mode |
| --- | ---: | ---: | ---: | --- |
| `src/Subcore.Core/Hosts/Content/rules/AGENTS.md` | 30 | 2,223 | 556 | Always loaded |

### 3.2 Skills (24 Skills) & Frontmatter Metadata Overhead

Hosts load only each skill's YAML frontmatter (`name`, `description`, mode flag) at session start; the skill body is loaded lazily only when the skill is triggered.

- Note on `test`: `src/Subcore.Core/Hosts/Content/skills/test/SKILL.md` is a standalone file (21 lines, 1,321 B total: 207 B frontmatter + 1,114 B body across 15 body lines).
- The other 23 skills combine `PluginBundle.BuildSkillFrontmatter(...)` with `skills/<name>/body.md`.

| # | Skill | Mode | Refs | Body Lines | Body Bytes | Body Tok | AG FM Bytes (Tok) | CC FM Bytes (Tok) |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | `adopt` | UserOnly | 0 | 20 | 1,660 | 415 | 217 (55) | 217 (55) |
| 2 | `comps` | AgentOnly | 0 | 24 | 2,009 | 503 | 208 (52) | 202 (51) |
| 3 | `defs` | AgentOnly | 1 | 22 | 2,106 | 527 | 250 (63) | 244 (61) |
| 4 | `docs` | Unified | 1 | 20 | 1,388 | 347 | 137 (35) | 137 (35) |
| 5 | `harmony` | AgentOnly | 2 | 26 | 2,150 | 538 | 260 (65) | 254 (64) |
| 6 | `jobs` | AgentOnly | 0 | 22 | 1,825 | 457 | 198 (50) | 192 (48) |
| 7 | `live` | AgentOnly | 0 | 21 | 1,468 | 367 | 236 (59) | 230 (58) |
| 8 | `localization` | AgentOnly | 0 | 21 | 1,627 | 407 | 206 (52) | 200 (50) |
| 9 | `loop` | AgentOnly | 1 | 22 | 1,793 | 449 | 215 (54) | 209 (53) |
| 10 | `migrate` | Unified | 0 | 23 | 1,432 | 358 | 148 (37) | 148 (37) |
| 11 | `new` | Unified | 0 | **27** | 1,549 | 388 | 125 (32) | 125 (32) |
| 12 | `patches` | AgentOnly | 1 | 12 | 1,479 | 370 | 256 (64) | 250 (63) |
| 13 | `performance` | AgentOnly | 0 | 21 | 1,684 | 421 | 199 (50) | 193 (49) |
| 14 | `publish` | UserOnly | 0 | 24 | 1,518 | 380 | 192 (48) | 192 (48) |
| 15 | `quests` | AgentOnly | 0 | 15 | 1,760 | 440 | 200 (50) | 194 (49) |
| 16 | `rendering` | AgentOnly | 1 | 18 | 1,898 | 475 | 219 (55) | 213 (54) |
| 17 | `saving` | AgentOnly | 0 | 22 | 1,883 | 471 | 225 (57) | 219 (55) |
| 18 | `scenario` | Unified | 1 | 20 | 1,360 | 340 | 181 (46) | 181 (46) |
| 19 | `source` | AgentOnly | 1 | 26 | **2,866** | **717** | 277 (70) | 271 (68) |
| 20 | `storyteller` | AgentOnly | 1 | 19 | 1,666 | 417 | 225 (57) | 219 (55) |
| 21 | `test` | Unified | 0 | 15* | 1,114* | 279* | 207 (52) | 207 (52) |
| 22 | `tutorial` | Unified | 1 | 20 | 2,266 | 567 | 164 (41) | 164 (41) |
| 23 | `ui` | AgentOnly | 1 | 23 | 2,098 | 525 | 219 (55) | 213 (54) |
| 24 | `world` | AgentOnly | 0 | 16 | 1,923 | 481 | 195 (49) | 189 (48) |
| - | **Total (24 skills)** | - | **12** | **499** | **42,522** | **10,631** | **4,959 (1,240)** | **4,863 (1,216)** |

*\*`test/SKILL.md` on disk is 21 lines / 1,321 B (~331 tokens) including its 207 B frontmatter.*

- **Combined skill files on disk:** `47,481 B` (Antigravity) / `47,385 B` (Claude Code).
- **Always-loaded metadata headers only:** `4,959 B` (~1,240 tokens) on Antigravity; `4,863 B` (~1,216 tokens) on Claude Code (`user-invocable: false` is 6 B shorter per `AgentOnly` skill than `disable-slash-command: true`).

### 3.3 Lazy Reference Files (12 References)

Loaded only when a skill explicitly directs the agent to read deeper domain details:

| # | Skill | Reference File | Lines | UTF-8 Bytes | Est. Tokens |
| ---: | --- | --- | ---: | ---: | ---: |
| 1 | `defs` | `references/defs-guide.md` | 73 | 4,009 | 1,003 |
| 2 | `docs` | `references/starlight-docs-spec.md` | 50 | 2,164 | 541 |
| 3 | `harmony` | `references/harmony3-patterns.md` | 82 | 4,455 | 1,114 |
| 4 | `harmony` | `references/transpilers-and-perf.md` | 32 | 2,973 | 744 |
| 5 | `loop` | `references/dev-loop.md` | 33 | 2,463 | 616 |
| 6 | `patches` | `references/xpath-patches.md` | 55 | **4,496** | **1,124** |
| 7 | `rendering` | `references/waylith-rendering.md` | 27 | 2,118 | 530 |
| 8 | `scenario` | `references/scenario-format.md` | **106** | 3,665 | 917 |
| 9 | `source` | `references/rimworld-entrypoints.md` | 45 | 3,282 | 821 |
| 10 | `storyteller` | `references/storyteller-comps.md` | 24 | 1,992 | 498 |
| 11 | `tutorial` | `references/first-mod-walkthrough.md` | 40 | 2,719 | 680 |
| 12 | `ui` | `references/ui-patterns.md` | 24 | 1,799 | 450 |
| - | **Total (12 references)** | - | **591** | **36,135** | **9,034** |

### 3.4 Specialist Subagents (7 Subagents)

Subagent bodies (`agents/<name>/body.md`) are loaded only inside the spawned subagent context. Every subagent enforces the **Universal Compact Report** contract (`status`, `findings` with **<= 6 bullets**, and `refs` with `<file_or_symbol>:<line_or_offset>` pointers — ~120–250 tokens returned to the parent session instead of raw logs or decompiled files).

| # | Agent | Read-Only | Body Lines | Body Bytes | Body Tok | AG FM Bytes (Tok) | CC FM Bytes (Tok) |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: |
| 1 | `migrator` | No | 28 | **1,573** | **394** | 284 (71) | 296 (74) |
| 2 | `navigator` | Yes | 28 | 1,331 | 333 | 260 (65) | 316 (79) |
| 3 | `publisher` | Yes | 27 | 1,336 | 334 | 235 (59) | 280 (70) |
| 4 | `researcher` | Yes | 28 | 1,327 | 332 | 267 (67) | 323 (81) |
| 5 | `reviewer` | Yes | 28 | 1,473 | 369 | 285 (72) | 352 (88) |
| 6 | `runner` | No | 28 | 1,380 | 345 | 281 (71) | 300 (75) |
| 7 | `triager` | Yes | 28 | 1,318 | 330 | 299 (75) | 377 (95) |
| - | **Total (7 agents)** | - | **195** | **9,738** | **2,435** | **1,911 (478)** | **2,244 (561)** |

---

## 4. Always-Loaded Session Overhead & Baseline Comparison

### 4.1 Always-Loaded Session Overhead (v1.0.0)

| Layer | Antigravity Bytes (Tok) | Claude Code Bytes (Tok) | Loading Behavior |
| --- | ---: | ---: | --- |
| MCP Tools array (14 tools) | 13,428 (3,357) | 13,428 (3,357) | Always loaded |
| MCP Prompts array (8 prompts) | 2,551 (638) | 2,551 (638) | Always loaded |
| MCP Server Instructions | 1,001 (251) | 1,001 (251) | Always loaded |
| Plugin `AGENTS.md` | 2,223 (556) | 2,223 (556) | Always loaded |
| 24 Skill metadata headers (frontmatter) | 4,959 (1,240) | 4,863 (1,216) | Always loaded |
| **Core Always-Loaded Total** | **24,162 (6,041)** | **24,066 (6,017)** | **~3.0% of 200K context** |
| 7 Subagent metadata headers (frontmatter) | 1,911 (478) | 2,244 (561) | Host-loaded agent registry |
| **Max Always-Loaded Total (incl. agent headers)** | **26,073 (6,519)** | **26,310 (6,578)** | **~3.3% of 200K context** |
| Lazy Skill bodies (24) + References (12) + Agent bodies (7) | 88,395 (22,099) | 88,395 (22,099) | **Lazy-loaded on demand only** |

### 4.2 Historical Comparison (`ENG-945`, `ENG-950`, `ENG-957`)

| Milestone | Tools | Prompts | Tools Bytes (Tok) | Prompts Bytes (Tok) | Instructions Bytes (Tok) | Combined MCP Bytes (Tok) | Avg Bytes / Tool |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **v0.4.0** (`ENG-945`, `ENG-950`) | 4 | 1 | 4,308 (1,077) | 366 (92) | 507 (127) | 5,181 (1,296) | 1,077 B |
| **v0.5.0** (`ENG-945`, `ENG-957`) | 5 | 1 | 5,823 (1,456) | 366 (92) | 666 (167) | 6,855 (1,714) | 1,165 B |
| **v0.6.0** (`ENG-945`) | 7 | 1 | 7,608 (1,902) | 366 (92) | 809 (203) | 8,783 (2,196) | 1,087 B |
| **v0.7.0** (`ENG-945`) | 8 | 1 | 7,743 (1,936) | 366 (92) | 914 (229) | 9,023 (2,256) | 968 B |
| **v1.0.0** (`ENG-996`) | **14** | **8** | **13,428 (3,357)** | **2,551 (638)** | **1,001 (251)** | **16,980 (4,245)** | **958 B** |

### 4.3 Token Savings from Domain-Slot Architecture & Symbol Graph

1. **Domain-slot multiplexing (`958 B / tool`):** Consolidating 50+ operations into 14 domain-scoped tools (`action="..."`) kept average schema size down to **958 B** (~240 tokens/tool), down from 1,077 B in v0.4.0.
2. **Symbol graph vs. raw decompiled `.cs` files (`ENG-957`):** On the 5-question RimWorld 1.7 benchmark in Claude Code, `subcore_src` (Arm A v2) used **144,812 total tokens** vs. **247,323 tokens** for plain grep/read (Arm B) — **41.4% fewer total tokens**, **48.2% fewer incremental + output tokens** (37,400 vs. 72,194), **50.1% lower cost** ($0.3719 vs. $0.7446), and **5.34x faster wall time** (33.6 s vs. 179.6 s).
3. **Compact log summary & subagent report contract (`ENG-950`):** `subcore_log` returns compact summaries first (`entry_id` drilldown on demand) instead of multi-MB `Player.log` dumps, and all 7 specialist subagents return `<= 6` bullets (~120–250 tokens), preventing raw exploration output from polluting the parent context. The entire `~6,017–6,578` token always-loaded footprint is recovered within a single `subcore_src` or `subcore_log` call.

---

## 5. Worst Offenders & Recommendations

### 5.1 Largest Components Observed

- **Largest MCP tools:** `subcore_dev` (1,556 B / 389 tok), `subcore_harmony` (1,227 B / 307 tok), `subcore_link_act` (1,200 B / 300 tok). None exceed 400 tokens.
- **Longest skill bodies:** `source` (2,866 B / 717 tok, 26 lines), `tutorial` (2,266 B / 567 tok, 20 lines), `harmony` (2,150 B / 538 tok, 26 lines); max line count is `new` at **27 lines** (1,549 B / 388 tok). All 24 are well under the `< 45` line cap.
- **Largest lazy references:** `patches/xpath-patches.md` (4,496 B / 1,124 tok, 55 lines), `harmony/harmony3-patterns.md` (4,455 B / 1,114 tok, 82 lines), `defs/defs-guide.md` (4,009 B / 1,003 tok, 73 lines).
- **Largest subagent body:** `migrator` (1,573 B / 394 tok, 28 lines).

### 5.2 Recommendations

1. **No immediate trimming required for v1.0.0:** Every target (`< 14,500 B` tools, `< 1,400 B` instructions, `< 45` lines per skill) passes with healthy headroom (7.4%–40.0%).
2. **Future v1.x guardrails:** If adding new MCP tools or actions, keep `Schema_and_instructions_stay_within_token_budget` as a hard CI gate and prefer adding actions to existing domain tools rather than introducing new top-level tools.
3. **Keep `source` body concise:** At 2,866 B (~717 tok), `source` is the largest skill body; any future examples should be appended to `skills/source/references/rimworld-entrypoints.md` rather than `body.md`.
