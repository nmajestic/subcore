---
title: "Working with AI assistants"
description: "Get great RimWorld 1.7 modding results with Claude Code, Claude Desktop, Antigravity, T3 Code, Cursor, Codex, OpenCode, and VS Code using Subcore."
sidebar:
  order: 3
  label: Working with AI assistants
---

This guide explains what Subcore installs into your AI coding assistant, how to prompt it for clean RimWorld 1.7 mods on the first try, and how to set up repo-level `AGENTS.md` instructions, role-based model routing, and safe parallel work. If you have not connected your AI host yet, start with [Getting started](01-getting-started.md).

## Why AI assistants struggle with RimWorld (and how Subcore fixes it)

Left on its own inside a RimWorld mod repository, even a strong coding model hits three predictable walls:

- **Outdated memory:** Models often reach for RimWorld 1.4 or 1.5 APIs, older Harmony conventions, or XML tag names that changed in 1.7.
- **No visibility into your game:** Without access to your local vanilla XML defs and decompiled C# assemblies, the assistant guesses field names, inheritance chains, and method signatures.
- **No feedback loop:** Even when code looks reasonable on screen, the assistant cannot dry-run an XPath patch, build against 1.7, launch a test game, or read the RimWorld log to see what actually broke.

Subcore closes all three gaps. It gives your assistant direct lookup tools into your installed RimWorld 1.7 files, a sandboxed test game that never touches your real saves, live inspection of running colonies, and curated RimWorld 1.7 skills. Instead of guessing and waiting for you to paste red error logs back into chat, the assistant can inspect vanilla first, write the change, test it in-game, and fix its own mistakes.

## What gets installed into your AI tool

Running `subcore install` wires your AI host up with four layers of RimWorld 1.7 capability. Your assistant calls them automatically as needed, and knowing what is available helps you ask for the right checks.

### 14 focused MCP tools

Subcore exposes 14 MCP tools grouped around the real modding workflow:

- **Inspecting game code, defs, and Harmony:** `subcore_src`, `subcore_def`, and `subcore_harmony` read RimWorld 1.7 C# source and IL, search and resolve vanilla or DLC XML defs, trace callers, and audit Harmony patch targets and conflicts.
- **Checking, building, launching, and reading logs:** `subcore_verify`, `subcore_dev`, `subcore_status`, and `subcore_log` handle compound preflight checks, linting, XPath dry-runs, building, deploying, launching isolated test games, and reading mod-grouped error summaries.
- **Interacting with a live colony:** `subcore_link_read`, `subcore_link_act`, and `subcore_capture` inspect live game state, run test actions or hot reloads, and capture PNG screenshots (see [Live testing and debugging](05-live-testing-and-debugging.md)).
- **Running automated scenarios:** `subcore_scenario` validates and runs deterministic seeded test scenarios (see [Scenarios and compatibility](06-scenarios-and-compatibility.md)).
- **Updates, configuration, and project lifecycle:** `subcore_diff`, `subcore_config`, and `subcore_project` check RimWorld update impacts, inspect or update config, scaffold or adopt mods, sync docs, and stage releases.

For the complete tool-by-tool breakdown, see the [Command cheat sheet](08-command-cheat-sheet.md#mcp-tools).

### 8 built-in workflows (slash commands)

Subcore ships 8 MCP prompts that appear as slash commands in hosts that support them (or as guided workflows your assistant can follow):

| Prompt | Who can invoke it | What it does |
| --- | --- | --- |
| `/test` | You or AI | Builds, deploys, and launches your mod in an isolated test game, then summarizes load time and any errors or warnings. |
| `/scenario` | You or AI | Validates and runs a deterministic YAML scenario and reports pass/fail assertions, elapsed time, and TPS. |
| `/new` | You or AI | Scaffolds a fresh RimWorld 1.7 mod (`xml`, `csharp`, or `harmony`) and verifies it passes lint. |
| `/docs` | You or AI | Validates or syncs your mod's documentation pages. |
| `/migrate` | You or AI | Compares two indexed RimWorld builds and analyzes what changed for your mod. |
| `/tutorial` | You or AI | Walks you step-by-step through setup, XML, Harmony, live testing, or publishing. |
| `/adopt` | User-only | Standardizes an existing mod repo onto RimWorld 1.7 and Subcore conventions on a `subcore/adopt` branch, starting with a dry-run preview. |
| `/publish` | User-only | Runs strict release checks and stages a Steam Workshop release, starting with a dry-run preview. |

> **Note:** `/adopt` and `/publish` are marked **user-only** on purpose (`disable-model-invocation: true`). Your assistant will never run repository migrations or release staging unless *you* invoke them explicitly.

### 25 RimWorld 1.7 skills

Subcore bundles 25 focused RimWorld 1.7 skills: the 8 workflows above plus 17 topic guides covering the dev loop, C# source exploration, XML defs, XPath patches, Harmony 3.0, live inspection, UI, Waylith rendering, `textures` (a style guide measured from vanilla art, with separate sheets for items and buildings, pawns, icons, terrain and effects, and storyteller portraits, plus file naming and masks), storytellers, world generation, quests, comps, jobs, localization, saving, and performance.

In skill-aware hosts (such as Claude Code, Antigravity, and T3 Code), skills load **only when relevant to your task**. Tweaking a `ThingDef` will not clutter your context with Waylith shader rules or texture sheet rules; your assistant pulls in just the guide it needs for the work in front of it.

### 11 specialist helpers (subagents)

In hosts that support subagents, Subcore installs 11 specialist helpers your main assistant can delegate focused work to. Six are strictly **read-only** investigators, and five can make **scoped edits**:

| Helper | Access | What it does |
| --- | --- | --- |
| `architect` | Read-only | **Strictly read-only** system design, task breakdown, and trade-off analysis; never writes production code (delegates coding, UI, or art to `implementer`, `designer`, or `artist`). |
| `navigator` | Read-only | Traces RimWorld 1.7 C# source, callers, overrides, and IL to explain how vanilla implements a mechanic or inspect patch targets. |
| `researcher` | Read-only | Searches vanilla and DLC XML defs, checks `ParentName` inheritance, and traces how C# reads def fields. |
| `reviewer` | Read-only | Audits general RimWorld 1.7 C#/XML quality and architectural regressions alongside Harmony 3.0 patches, transpilers, and cross-mod conflicts. |
| `triager` | Read-only | Investigates failed test runs, logs, and live crashes to isolate root causes and failing symbols. |
| `publisher` | Read-only | Runs a release pre-flight audit on mod lint, `About.xml`, `Preview.png`, and documentation readiness. |
| `implementer` | Scoped edits | Writes scoped RimWorld 1.7 C#, Harmony 3.0, and XML def/patch code with preflight verification. |
| `designer` | Scoped edits | Builds RimWorld IMGUI (`MainTabWindow`, dialogs, `ModSettings`), Starlight docs & custom web pages, and Workshop presentation (verified with `ui_tree`, `capture window`, and `docs_check`). |
| `artist` | Scoped edits | Draws RimWorld 1.7 textures in the vanilla style: items, buildings, pawns, apparel, icons, terrain, masks, and `Preview.png`. It draws SVG, renders it to PNG from the shell (needs `rsvg-convert` or a similar renderer), and checks the result with `subcore_capture(action="def")`. |
| `runner` | Scoped edits | Authors and runs deterministic seeded test scenarios under `Scenarios/` and reports pass/fail and TPS metrics. |
| `migrator` | Scoped edits | Runs cross-build RimWorld update impact reports and applies focused migration fixes for a single mod. |

#### Multi-model orchestration and per-role thinking levels

By default, every helper inherits your current chat model so there are no surprise token bills. When you opt into **role-based model routing**, you can pair specialized models, providers, and reasoning effort levels per role. For example, you can run `architect` and `reviewer` on a deep-reasoning model at `high` or `xhigh` effort, `implementer` on a fast coding model at `medium` effort, and `designer` or `artist` on Opus or a strong visual model, with automatic fallbacks if a provider hits a limit.

See [Role-based model routing](07-configuration-and-safety.md#role-based-model-routing) for the schema, the config screen, CLI commands, and built-in templates for Claude, Antigravity, Codex, and OpenCode.

## How to prompt your AI for great RimWorld mods

You do not need rigid prompt templates. Plain English works best, especially when you remind your assistant to **check the real game first** and **verify its own changes** before calling a task done.

### Everyday prompts you can copy and paste

**Adding a new item grounded in vanilla XML:**
> "Look up how vanilla survival meals (`MealSurvivalPack`) are defined in RimWorld 1.7, then add a new travel ration that spoils slowly, gives a small mood bonus, and can be cooked at a campfire or stove. Check the XML with preflight before finishing."

**Checking and testing before you launch the game yourself:**
> "Run preflight on my mod, fix any XML or C# issues you find, then deploy and launch it in a test game and tell me if anything broke on startup."

**Debugging a gameplay bug in a live colony:**
> "Colonists stop hauling when this mod is active. Check the hauling job and work giver code in RimWorld 1.7, inspect my Harmony patches, and see what is interfering. Use a live test game if needed."

**Checking compatibility against other mods:**
> "Check whether any of my Harmony patches conflict with other mods in my `harmony` profile, and tell me if any transpiler looks fragile."

**Writing an automated regression test:**
> "Write a seeded scenario that spawns 5 of my custom items, lets colonists use them, saves and reloads the game, and checks that TPS stays healthy and no errors appear in the log."

**Updating a mod after a RimWorld patch:**
> "Check what changed between the previous RimWorld build and the current one for this mod, list anything that broke in C# or defs, and walk me through the fixes."

### Practical habits that save hours

- **Ask it to inspect vanilla first.** Saying *"look up how vanilla does X first"* nudges the assistant to read real RimWorld 1.7 XML and C# through `subcore_def` and `subcore_src` before writing code.
- **Prefer XML before Harmony.** Ask for a new Def or an XPath patch whenever vanilla already supports the behavior. Pure XML is faster to verify with offline dry-runs and far less likely to clash with other mods.
- **End requests with preflight and a test run.** Adding *"run preflight and test it in-game"* catches misspelled def names, broken references, and Harmony parameter mismatches in seconds instead of three manual launches later.
- **Keep each request focused.** One clear feature or bug fix per prompt (such as *"add the stove recipe and verify crafting it"*) produces much cleaner, easier-to-review diffs than asking for an entire overhaul at once.

Want to walk through this loop on a real project? Follow [Build your first mod](04-your-first-mod.md).

## Repo instructions (`AGENTS.md`) and T3 Code workspaces

Global skills teach your assistant how RimWorld 1.7 and Subcore work in general. A repository-level `AGENTS.md` teaches it the specifics of **your** mod: its package ID, folder structure, whether it uses XML, C#, or Harmony, and which verification commands belong to that repo.

### Managing `AGENTS.md` and host shims

Subcore provides three commands to keep repo instructions accurate and compact:

```bash
# Create AGENTS.md (and host shims) for the current mod folder
subcore agents init

# Refresh the Subcore-managed section later without touching your own notes
subcore agents sync

# Check whether AGENTS.md or its shims have drifted out of date
subcore agents check
```

How `subcore agents` stays out of your way:

- **Your custom notes stay safe.** Subcore writes its instructions inside clearly marked managed blocks. Everything you write outside those blocks (design rules, lore conventions, naming guides) stays untouched when you run `subcore agents sync`.
- **Optional host shims.** Different AI editors read different instruction files. By default, Subcore manages `CLAUDE.md`, and you can pass `--shims` with any comma-separated mix of `claude`, `gemini`, `cursor`, or `none` to maintain tiny pointer files at `CLAUDE.md`, `GEMINI.md`, and `.cursor/rules/subcore.mdc` pointing back to `AGENTS.md`.
- **Multi-mod workspaces.** Pass `--all` to `sync` or `check` every mod in your configured projects folder, or `--workspace` to generate a workspace-level `AGENTS.md`.

### Setting up T3 Code with `--t3`

If you use [T3 Code](https://t3.codes), pass the opt-in `--t3` flag to `subcore new`, `subcore adopt`, `subcore agents init`, or `subcore agents sync`:

```bash
subcore agents init --t3
```

This creates (or non-destructively merges into) a `t3.json` file at your repo root with:

- **Worktree threads enabled by default** (`"defaultThreadEnvMode": "worktree"`), so every T3 Code thread works in its own isolated git worktree.
- **Four project scripts** wired directly into T3 Code's UI:
  - **Build & Check** (`subcore check`)
  - **Deploy & Launch** (`subcore deploy --launch`)
  - **Run Scenarios** (`subcore scenario run`)
  - **Hot Reload** (`subcore deploy --watch --hot-reload`)

If you already have a `t3.json` with custom settings or scripts, `--t3` preserves them and only appends missing preset scripts (unless you explicitly pass `--overwrite`).

## Working safely in parallel

AI workflows often run more than one task at once, such as testing a Harmony refactor in one T3 Code worktree thread while polishing XML defs or docs in another.

Subcore keeps those tasks cleanly separated:

- **Linked git worktrees work out of the box.** Subcore resolves paths relative to the worktree you are in, so an assistant inside a linked worktree builds, lints, and deploys *that* branch's files rather than your main checkout.
- **Isolated test profiles protect your real game.** Every test launch runs in a sandboxed Subcore profile (`default`, or custom profiles like `harmony` defined in `config.json`), leaving your personal RimWorld saves, Workshop subscriptions, and everyday mod list untouched.
- **Optional automatic parallel work (`subcore config parallel`).** Off by default. Turn it on (`subcore config parallel on --sync`) to tell assistants to always split work across subagents, small tasks too, with a limit you set from `2` to `16` (default `4`). Each writing subagent edits only its own files, while builds, deploys, launches, and scenario runs stay one at a time. It works even with model routing off and can be overridden per mod; see [Parallel work](07-configuration-and-safety.md#parallel-work).

To configure profiles, host overrides, and safety boundaries, read [Configuration and safety](07-configuration-and-safety.md). If your AI host does not pick up Subcore's tools after setup, check [Troubleshooting](09-troubleshooting.md).
