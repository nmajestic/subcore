# ENG-989: Complete Subcore Skills & Subagents Audit

Linear: ENG-989 & ENG-993B · Milestone v0.10.0

This document audits all 24 Subcore skills and 7 specialist subagents packaged in `PluginBundle.Antigravity` and `PluginBundle.ClaudeCode` (`src/Subcore.Core/Hosts/PluginBundle.cs`).

## 1. Complete Skill Map (24 Skills)

All 24 skill names obey `^[a-z]+$`, have non-overlapping trigger descriptions, stay under the 45-line body budget, and contain zero host-specific names (`Claude`, `Antigravity`, `~/.claude`, `~/.gemini`).

| Skill | Audience | Invocation Mode | Slash Command | Trigger Description | Body Lines | Reference Files | Token-Efficient (<45 lines) | Host-Agnostic |
|---|---|---|---|---|---|---|---|---|
| `loop` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when testing a RimWorld 1.7 mod, building, deploying, launching RimWorld, or when a mod throws errors, fails to load, or crashes in a test game. | 22 | `dev-loop.md` | Pass | Pass |
| `source` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when exploring RimWorld 1.7 C# code, asking how RimWorld decides or implements a mechanic, tracing callers, field reads/writes, overrides, subtypes, or inspecting a vanilla method or def field's C# usage. | 26 | `rimworld-entrypoints.md` | Pass | Pass |
| `defs` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when creating, inspecting, explaining, or validating RimWorld 1.7 XML defs, checking valid def fields or C# field usage, finding vanilla def templates, or checking def references. | 22 | `defs-guide.md` | Pass | Pass |
| `patches` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when modifying existing vanilla, DLC, or mod RimWorld 1.7 XML defs using XPath PatchOperations, writing Patches/*.xml files, or dry-running and testing XML patches before deployment. | 12 | `xpath-patches.md` | Pass | Pass |
| `harmony` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when writing, reviewing, checking, or debugging Harmony 3.0 C# patches or transpilers for RimWorld 1.7, inspecting method IL, generating patch skeletons, or checking mod patch conflicts. | 26 | `harmony3-patterns.md`, `transpilers-and-perf.md` | Pass | Pass |
| `live` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when inspecting or manipulating a running RimWorld 1.7 instance via Subcore Link, reading live game state, triggering in-game actions, or capturing live screenshots. | 21 | None | Pass | Pass |
| `ui` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when building RimWorld 1.7 IMGUI windows, MainTabWindow tabs, Mod.DoSettingsWindowContents settings dialogs, or inspecting UI layout and scroll views. | 23 | `ui-patterns.md` | Pass | Pass |
| `rendering` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when working with RimWorld 1.7 Waylith and Vulkan rendering, PawnRenderNode, Graphic subclasses, shaders, materials, or visual render captures. | 18 | `waylith-rendering.md` | Pass | Pass |
| `storyteller` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when creating or tuning RimWorld 1.7 StorytellerDef, StorytellerCompProperties, IncidentDef, IncidentWorker, threat points, or colony event pacing. | 19 | `storyteller-comps.md` | Pass | Pass |
| `world` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when building RimWorld 1.7 WorldGenStep, GenStep map generation, FactionDef, WorldObject, or seeded world-level generation. | 16 | None | Pass | Pass |
| `quests` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when authoring RimWorld 1.7 QuestScriptDef, QuestNode, Slate variables, QuestPart, or LordJob/LordToil group AI state machines. | 15 | None | Pass | Pass |
| `comps` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when implementing RimWorld 1.7 ThingComp, HediffComp, MapComponent, GameComponent, or WorldComponent lifecycle hooks and CompProperties. | 24 | None | Pass | Pass |
| `jobs` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when writing RimWorld 1.7 JobDef, WorkGiver, JobDriver, Toil sequences, ThinkNode, or pawn reservation and haul/work behaviors. | 22 | None | Pass | Pass |
| `localization` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when adding or validating RimWorld 1.7 translations under Languages/, Keyed strings, DefInjected XML, or GrammarResolver rules. | 21 | None | Pass | Pass |
| `saving` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when persisting RimWorld 1.7 mod state with IExposable, ExposeData, Scribe_Values, Scribe_References, Scribe_Collections, or debugging save/load errors. | 22 | None | Pass | Pass |
| `performance` | Modder / Agent | Agent-only (`disable-slash-command: true` / `user-invocable: false`) | None | Use when profiling or optimizing RimWorld 1.7 mod TPS, tick budgets, per-tick allocations, caching, or diagnosing colony lag. | 21 | None | Pass | Pass |
| `test` | Modder & Agent | Unified (agent-triggered + user slash) | `/test` (`/subcore:test` in Claude Code) | Deploy and launch the current RimWorld 1.7 mod in an isolated test game and report its errors. Use when asked to test a mod, run /test, or verify mod changes in-game. | 15 (21 total) | None | Pass | Pass |
| `scenario` | Modder & Agent | Unified (agent-triggered + user slash) | `/scenario` (`/subcore:scenario` in Claude Code) | Use when creating, running, or debugging deterministic seeded RimWorld 1.7 YAML/JSON test scenarios under Scenarios/ or running /scenario. | 20 | `scenario-format.md` | Pass | Pass |
| `new` | Modder & Agent | Unified (agent-triggered + user slash) | `/new` (`/subcore:new` in Claude Code) | Use when scaffolding a new RimWorld 1.7 mod repository from a template or running /new. | 27 | None | Pass | Pass |
| `docs` | Modder & Agent | Unified (agent-triggered + user slash) | `/docs` (`/subcore:docs` in Claude Code) | Use when authoring, checking, or syncing Starlight mod documentation under docs/ or running /docs. | 20 | `starlight-docs-spec.md` | Pass | Pass |
| `migrate` | Modder & Agent | Unified (agent-triggered + user slash) | `/migrate` (`/subcore:migrate` in Claude Code) | Use when analyzing or migrating a RimWorld mod across game builds and version updates or running /migrate. | 23 | None | Pass | Pass |
| `tutorial` | Beginner Modder | Unified (agent-triggered + user slash) | `/tutorial` (`/subcore:tutorial` in Claude Code) | Use when guiding a beginner through building, validating, and spawning their first RimWorld 1.7 mod or running /tutorial. | 20 | `first-mod-walkthrough.md` | Pass | Pass |
| `adopt` | Modder (explicit) | User-only (`disable-model-invocation: true`) | `/adopt` (`/subcore:adopt` in Claude Code) | Standardize an existing RimWorld mod repository onto RimWorld 1.7 and Subcore conventions on a subcore/adopt branch. Invoke explicitly via /adopt. | 20 | None | Pass | Pass |
| `publish` | Modder (explicit) | User-only (`disable-model-invocation: true`) | `/publish` (`/subcore:publish` in Claude Code) | Run pre-flight checks, dry-run release packaging, and prepare a Steam Workshop release. Invoke explicitly via /publish. | 24 | None | Pass | Pass |

## 2. Specialist Subagents Packaged (7 Subagents)

| Subagent | Mode | Antigravity Tools | Claude Code Tools & Enforcement | Body Lines |
|---|---|---|---|---|
| `navigator` | Read-only | `subcore_src`, `subcore_harmony` | `mcp__subcore__subcore_src`, `mcp__subcore__subcore_harmony` + `disallowedTools: Write, Edit, MultiEdit, Bash`, `permissionMode: plan` | 28 |
| `researcher` | Read-only | `subcore_def`, `subcore_src` | `mcp__subcore__subcore_def`, `mcp__subcore__subcore_src` + `disallowedTools: Write, Edit, MultiEdit, Bash`, `permissionMode: plan` | 28 |
| `reviewer` | Read-only | `subcore_harmony`, `subcore_src`, `subcore_link_read` | `mcp__subcore__subcore_harmony`, `mcp__subcore__subcore_src`, `mcp__subcore__subcore_link_read` + `disallowedTools: Write, Edit, MultiEdit, Bash`, `permissionMode: plan` | 28 |
| `triager` | Read-only | `subcore_log`, `subcore_status`, `subcore_src`, `subcore_link_read` | `mcp__subcore__subcore_log`, `mcp__subcore__subcore_status`, `mcp__subcore__subcore_src`, `mcp__subcore__subcore_link_read` + `disallowedTools: Write, Edit, MultiEdit, Bash`, `permissionMode: plan` | 28 |
| `runner` | Scenario-mutating | `subcore_scenario`, `subcore_link_read`, `subcore_log` | `mcp__subcore__subcore_scenario`, `mcp__subcore__subcore_link_read`, `mcp__subcore__subcore_log`, `Read`, `Write`, `Edit` | 28 |
| `migrator` | Analysis + optional scoped edits | `subcore_diff`, `subcore_verify`, `subcore_harmony` | `mcp__subcore__subcore_diff`, `mcp__subcore__subcore_verify`, `mcp__subcore__subcore_harmony`, `Read`, `Edit` | 28 |
| `publisher` | Read-only pre-flight | `subcore_verify` | `mcp__subcore__subcore_verify` + `disallowedTools: Write, Edit, MultiEdit, Bash`, `permissionMode: plan` | 27 |

## 3. ENG-989 Audit Checklist

- [x] All 24 skills embedded in `Subcore.Core.csproj` under `Subcore.Plugin.skills.*` (sorted alphabetically) and packaged in both `PluginBundle.Antigravity` and `PluginBundle.ClaudeCode`.
- [x] All 12 skill reference documents embedded and identically packaged in both plugin layouts.
- [x] All 7 specialist subagent bodies embedded in `Subcore.Core.csproj` under `Subcore.Plugin.agents.*` and packaged as `agents/<name>.md` in both plugin layouts (`"agents"` removed from `Antigravity` `EmptyDirs`).
- [x] Naming invariant enforced: all 24 skill names and 7 agent names match `^[a-z]+$` with zero collisions.
- [x] Invocation modes verified: 16 agent-only (`disable-slash-command: true` / `user-invocable: false`), 6 unified slash commands (`test`, `scenario`, `new`, `docs`, `migrate`, `tutorial`), 2 user-only destructive/release commands (`adopt`, `publish` with `disable-model-invocation: true`).
- [x] Subagent host enforcement verified: Antigravity agents declare `subagent: true`, `mainAgent: false`, and logical `tools:` lists; Claude Code read-only agents declare `disallowedTools: Write, Edit, MultiEdit, Bash`, `permissionMode: plan`, and `mcp__subcore__*` allowlists.
- [x] Token efficiency verified: every skill body is `< 45` lines (max 27 lines) and `rules/AGENTS.md` is `< 55` lines.
- [x] Host-agnostic bodies verified: zero occurrences of `Claude`, `Antigravity`, `~/.claude`, or `~/.gemini` in any skill body.
- [x] Strict host CLI validation passes: `agy plugin validate --strict` and `claude plugin validate --strict` both pass via `PluginSkillsTests`.
