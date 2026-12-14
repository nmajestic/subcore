# ENG-992: Specialist subagent roster, host packaging, and compact report format

Linear: ENG-992 · Milestone v0.10.0

This document defines Subcore's specialist subagent roster, naming and collision rules, exact MCP
tool allowlists, host packaging format for Antigravity and Claude Code plugins (grounded in
[eng-943-host-registration.md](eng-943-host-registration.md) and
`src/Subcore.Core/Hosts/PluginBundle.cs`), and the universal compact report format returned to the
parent agent.

## 1. Naming & Collision Rules

Every Subcore specialist subagent must obey two strict naming invariants:

1. **Single lowercase word, no dashes:** Every subagent name must match `^[a-z]+$` (letters only,
   no hyphens, underscores, spaces, or colons).
2. **Zero skill/command collisions:** Subagent names must never collide with any existing or planned
   Subcore skill or slash command name:
   `loop`, `test`, `source`, `defs`, `patches`, `harmony`, `live`, `scenario`, `migrate`, `new`,
   `adopt`, `docs`, `publish`, `beginner`, `ui`, `performance`, `save`, `assets`, `storyteller`,
   `compat`.

| Subagent | Pattern check (`^[a-z]+$`) | Related skill/command | Collision? |
|---|---|---|---|
| `navigator` | Pass | `source` | None |
| `researcher` | Pass | `source`, `defs` | None |
| `reviewer` | Pass | `harmony`, `compat` | None |
| `triager` | Pass | `loop`, `live`, `test` | None |
| `runner` | Pass | `scenario`, `test`, `loop` | None |
| `migrator` | Pass | `migrate` | None |
| `publisher` | Pass | `publish`, `docs` | None |

## 2. Consolidated 7-Agent Roster

### Why `reviewer` and `auditor` are merged

Static Harmony patch review (`subcore_harmony(action="patch_check")`,
`subcore_harmony(action="transpile_match")`) and cross-mod conflict auditing
(`subcore_harmony(action="conflicts")`) operate on the exact same inputs (the mod's compiled
assembly, Harmony patch metadata, and installed mod assemblies) and require the exact same
toolset (`subcore_harmony`, `subcore_src`, `subcore_link_read`). Keeping them separate would create
routing ambiguity after building C# patches and duplicate context reads. Merging both into
`reviewer` yields a single, crisp read-only Harmony & compatibility review boundary.

### Roster Specification

> **Tool implementation status:** `subcore_src`, `subcore_def`, `subcore_harmony`, `subcore_log`,
> `subcore_status`, and `subcore_verify` (`patch_test`) are implemented in `src/Subcore.Mcp/Tools/`.
> `subcore_link_read`, `subcore_scenario`, `subcore_diff`, and `subcore_verify(action="lint")` are
> planned MCP tools/actions tracked for v0.10.0.

| Subagent | Mode | Job boundary | Exact MCP tool list |
|---|---|---|---|
| `navigator` | Read-only | Answers "how does RimWorld 1.7 implement X" by tracing C# types, callers, overrides, and method IL without reading raw decompiled files. | `subcore_src`, `subcore_harmony` (`action="il"`) |
| `researcher` | Read-only | Finds vanilla XML def templates, explains def fields and inheritance, and traces how C# reads those fields. | `subcore_def`, `subcore_src` |
| `reviewer` | Read-only | Reviews a mod's Harmony patches and transpilers and audits conflicts against other installed mods (static review + conflict audit). | `subcore_harmony`, `subcore_src`, `subcore_link_read` |
| `triager` | Read-only | Reads failed test runs, game logs, and live status to pinpoint root causes and failing symbols. | `subcore_log`, `subcore_status`, `subcore_src`, `subcore_link_read` |
| `runner` | Mutating | Writes and executes seeded test scenarios, then reports pass/fail and key simulation numbers. | `subcore_scenario`, `subcore_link_read`, `subcore_log` |
| `migrator` | Read-only analysis + optional scoped edits | Runs cross-build game-update impact reports on one mod and returns a prioritized breakage list (may apply scoped fixes when explicitly requested). | `subcore_diff`, `subcore_verify`, `subcore_harmony` |
| `publisher` | Read-only pre-flight audit | Runs mod lint checks, docs presence checks, and Steam Workshop `Preview.png` / `About.xml` verification, returning a release readiness checklist. | `subcore_verify` (`action="lint"`) |

### Per-Agent Operational Boundaries

1. **`navigator` (read-only)**
   - **Use when:** Investigating vanilla RimWorld 1.7 mechanics, call graphs, `Comp`/`Verb`/`Job`
     lifecycles, or IL targets before writing C# or Harmony code.
   - **Never:** Edit files, launch RimWorld, or dump entire decompiled `.cs` files into the report.
2. **`researcher` (read-only)**
   - **Use when:** Looking up vanilla XML `ThingDef`/`HediffDef`/`RecipeDef` templates, checking
     `ParentName` inheritance, or verifying which C# fields a def class actually consumes.
   - **Never:** Write XML files or run `subcore_dev`.
3. **`reviewer` (read-only)**
   - **Use when:** Auditing a mod's Harmony 3.0 prefixes, postfixes, transpilers, and cross-mod
     patch conflicts against installed mods.
   - **Never:** Modify C# patch code or deploy builds; report findings and line/IL refs back to the
     parent agent.
4. **`triager` (read-only)**
   - **Use when:** A test run fails, RimWorld logs errors/exceptions, or a background launch hangs.
   - **Never:** Edit mod code or restart the game; isolate the root cause from `subcore_log` +
     `subcore_status` + `subcore_src`.
5. **`runner` (mutating)**
   - **Use when:** Creating or running deterministic seeded scenarios to verify gameplay behavior
     and numeric invariants.
   - **Never:** Modify production mod C#/XML source files; mutations are scoped strictly to scenario
     definitions and scenario execution.
6. **`migrator` (read-only analysis + optional scoped edits)**
   - **Use when:** Upgrading a single mod across RimWorld builds or game updates to produce a
     prioritized breakage list (`subcore_diff`, `subcore_verify`, `subcore_harmony`).
   - **Never:** Perform broad multi-mod refactors; edits are limited to targeted migration fixes on
     the single target mod when explicitly asked.
7. **`publisher` (read-only pre-flight audit)**
   - **Use when:** Checking release readiness before packaging or uploading to Steam Workshop
     (`subcore_verify(action="lint")`, `About.xml`, `Preview.png`, and docs verification).
   - **Never:** Upload, publish, or mutate release artifacts.

## 3. Universal Compact Report Format

Every Subcore subagent **must** return its final response using this exact structure so parent
context stays small and predictable:

```markdown
status: done | blocked | failed
findings:
- <concise bullet 1>
- <concise bullet 2>
refs:
- <file_or_symbol>:<line_or_offset>
```

### Strict Formatting Rules

- **`status`:** Exactly one of `done`, `blocked`, or `failed`.
- **`findings`:** Maximum **6 bullet points**. Each bullet must be a single concise takeaway.
- **`refs`:** Compact pointers (`<file_or_symbol>:<line_or_offset>`), e.g.,
  `Verse.Pawn_HealthTracker.AddHediff:IL_0042` or `Patches/Weapons.xml:18`.
- **No large payloads:** **NEVER** paste large decompiled code blocks, multi-line XML dumps, or full
  `Player.log` excerpts back into the parent context. Summarize the cause and point to the ref.

## 4. Host Packaging Specification (`agents/*.md`)

Per [eng-943-host-registration.md](eng-943-host-registration.md) and
`src/Subcore.Core/Hosts/PluginBundle.cs`, Subcore packages native plugins for two plugin-capable
agent hosts (plus Claude Desktop's Code tab, which reuses Claude Code's plugin directory). Claude
Desktop's Chat tab supports MCP tools and MCP Prompts only and does not load `agents/*.md`.

| Aspect | Antigravity (App & CLI `agy`) | Claude Code (& Desktop Code tab) |
|---|---|---|
| Plugin root | `~/.gemini/config/plugins/subcore/` | `~/.claude/skills/subcore/` |
| Agent file path | `agents/<name>.md` | `agents/<name>.md` |
| `PluginBundle.cs` source | `Subcore.Plugin.agents.<name>.md` (replaces `EmptyDirs: ["agents"]`) | `Subcore.Plugin.agents.<name>.md` (added to `PluginBundle.ClaudeCode` files) |
| Frontmatter `name` | Single lowercase word (`^[a-z]+$`), matching `<name>` | Single lowercase word (`^[a-z]+$`), matching `<name>` |
| Frontmatter `description` | Trigger-style YAML folded scalar (`>-`) describing when to delegate | Trigger-style YAML folded scalar (`>-`) describing when to delegate |
| Tool allowlist field | `tools` (comma-separated or YAML list of allowed MCP/read-only tools) | `tools` (comma-separated or YAML list using `mcp__subcore__<tool>` names) |
| Read-only enforcement | Omit mutating tools from `tools` and set `disallowedTools` (e.g., write/edit/shell tools) | Omit mutating tools from `tools`, set `disallowedTools: Write, Edit, MultiEdit, Bash`, and `permissionMode: plan` (or `dontAsk` with read-only `tools`) |
| `runner` / `migrator` writes | `runner` allows `subcore_scenario` (+ file write for scenarios); `migrator` defaults read-only unless scoped edit is enabled | `runner` allows `mcp__subcore__subcore_scenario` (+ `Read, Write, Edit` scoped to scenarios); `migrator` defaults read-only or scoped `Edit` |

### Tool Name Mapping by Host

| Logical MCP tool | Antigravity `tools` entry | Claude Code `tools` entry |
|---|---|---|
| `subcore_src` | `subcore_src` | `mcp__subcore__subcore_src` |
| `subcore_def` | `subcore_def` | `mcp__subcore__subcore_def` |
| `subcore_harmony` | `subcore_harmony` | `mcp__subcore__subcore_harmony` |
| `subcore_log` | `subcore_log` | `mcp__subcore__subcore_log` |
| `subcore_status` | `subcore_status` | `mcp__subcore__subcore_status` |
| `subcore_verify` | `subcore_verify` | `mcp__subcore__subcore_verify` |
| `subcore_diff` | `subcore_diff` | `mcp__subcore__subcore_diff` |
| `subcore_scenario` | `subcore_scenario` | `mcp__subcore__subcore_scenario` |
| `subcore_link_read` | `subcore_link_read` | `mcp__subcore__subcore_link_read` |

### Reference Frontmatter Examples (`agents/navigator.md`)

**Antigravity (`~/.gemini/config/plugins/subcore/agents/navigator.md`):**

```yaml
---
name: navigator
description: >-
  Read-only RimWorld 1.7 C# codebase navigator. Use to answer how vanilla
  implements a mechanic, trace callers/overrides, or inspect target IL.
tools:
  - subcore_src
  - subcore_harmony
---
```

**Claude Code (`~/.claude/skills/subcore/agents/navigator.md`):**

```yaml
---
name: navigator
description: >-
  Read-only RimWorld 1.7 C# codebase navigator. Use to answer how vanilla
  implements a mechanic, trace callers/overrides, or inspect target IL.
tools: mcp__subcore__subcore_src, mcp__subcore__subcore_harmony
disallowedTools: Write, Edit, MultiEdit, Bash
permissionMode: plan
---
```

### Shared Agent Body Template

Both hosts share the same embedded body (`Subcore.Plugin.agents.<name>.body.md`), assembled by
`PluginBundle` using the same frontmatter + body pattern as `BuildSkill`:

1. **Role & Scope:** One-sentence boundary statement and explicit read-only (or scoped-write) rule.
2. **Tool Rules:** Exact MCP tool calls and action restrictions (e.g., `navigator` uses
   `subcore_src` and `subcore_harmony(action="il")` only; never read whole decompiled `.cs` files).
3. **Output Contract:** The exact Universal Compact Report Format (`status`, `findings` <= 6
   bullets, `refs`).
