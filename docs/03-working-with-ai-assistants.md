---
description: "How to get great RimWorld 1.7 modding results with Claude Code, Claude Desktop, Antigravity, T3 Code, Cursor, Codex, OpenCode, and VS Code using Subcore."
---

# Working with AI assistants

Subcore is built to make AI coding assistants genuinely useful for RimWorld 1.7 modding—whether you use Claude Code, Claude Desktop, Antigravity App or CLI (`agy`), T3 Code, Cursor, Codex CLI, OpenCode, or VS Code.

If you have not connected your AI tool yet, start with [Getting started](01-getting-started.md). Once `subcore install` has run, this guide shows you what your assistant can actually do, how to talk to it so you get clean mods on the first try, and how to set up repo instructions and parallel workspaces.

## Why AI assistants struggle with RimWorld—and what Subcore changes

On its own, an AI assistant is flying blind in a RimWorld mod folder:

- **Outdated memory:** Models tend to remember RimWorld 1.4 or 1.5 APIs, old Harmony patterns, or XML field names that changed in 1.7.
- **No access to the real game:** Without seeing your actual vanilla XML defs and decompiled C# code, the assistant guesses field names, inheritance chains, and method signatures.
- **No way to check its work:** Even when the code looks plausible, the assistant cannot build it, dry-run an XPath patch, launch a test game, or read the RimWorld log to see what broke.

Subcore closes all three gaps. It gives your assistant direct lookup tools into your installed RimWorld 1.7 code and defs, a safe sandboxed test game that never touches your real saves, live inspection of running colonies, and built-in RimWorld 1.7 know-how. Instead of guessing and hoping you will paste back red error logs, the assistant can look up how vanilla works, write the change, check it, test it in-game, and fix its own mistakes.

## What gets installed into your AI tool

When you run `subcore install`, Subcore wires your AI host up with four layers of RimWorld 1.7 support. You do not need to memorize any of them—your assistant uses them automatically—but knowing what is there helps you ask for the right things.

### 14 focused MCP tools

Subcore exposes 14 tools to your assistant, organized around the real modding workflow:

- **Looking up game code, defs, and patches:** `subcore_src`, `subcore_def`, and `subcore_harmony` let the assistant read RimWorld 1.7 C# source, inspect vanilla and DLC XML defs, trace callers, and check Harmony patch targets or conflicts.
- **Checking, building, launching, and reading logs:** `subcore_verify`, `subcore_dev`, `subcore_status`, and `subcore_log` handle preflight checks, linting, XPath dry-runs, building, deploying, launching the test game, and pulling clean error summaries.
- **Talking to a live game:** `subcore_link_read`, `subcore_link_act`, and `subcore_capture` let the assistant inspect a running colony, trigger test actions, and take screenshots (see [Live testing and debugging](05-live-testing-and-debugging.md)).
- **Running automated scenarios:** `subcore_scenario` validates and runs repeatable, seeded test scenarios to verify behavior over time (see [Scenarios and compatibility](06-scenarios-and-compatibility.md)).
- **Updates, settings, and project lifecycle:** `subcore_diff`, `subcore_config`, and `subcore_project` check RimWorld update impacts, inspect configuration, scaffold new mods, sync docs, and stage releases.

For the full tool and CLI breakdown, see the [Command cheat sheet](08-command-cheat-sheet.md).

### 8 built-in workflows (slash commands)

Subcore ships 8 MCP prompts that show up as slash commands in hosts that support them (or as guided workflows your assistant can follow):

- **`/test`** — Builds, deploys, and launches your mod in an isolated test game, then summarizes load time and any errors or warnings.
- **`/scenario`** — Validates and runs a deterministic YAML scenario and reports pass/fail results, elapsed time, and TPS.
- **`/new`** — Scaffolds a fresh RimWorld 1.7 mod (`xml`, `csharp`, or `harmony`) and verifies it passes lint.
- **`/docs`** — Checks or syncs your mod's documentation pages.
- **`/migrate`** — Compares RimWorld builds and analyzes what changed for your mod.
- **`/tutorial`** — Walks you step-by-step through setup, XML, Harmony, live testing, or publishing.
- **`/adopt`** *(user-only)* — Standardizes an existing mod repo onto RimWorld 1.7 and Subcore conventions on a `subcore/adopt` branch, starting with a dry-run preview.
- **`/publish`** *(user-only)* — Runs strict release checks and prepares a Steam Workshop release (with a dry-run preview first).

`/adopt` and `/publish` are marked **user-only** on purpose: your assistant will never trigger them on its own. They only run when *you* explicitly ask for them.

### 24 RimWorld 1.7 skills

Subcore bundles 24 focused RimWorld 1.7 skills (the 8 workflows above plus 16 topic guides covering the dev loop, C# source exploration, XML defs, XPath patches, Harmony 3.0, live inspection, UI, Waylith rendering, storytellers, world generation, quests, comps, jobs, localization, saving, and performance).

In hosts that support skills (like Claude Code, Antigravity, and T3 Code), these load **only when they are relevant to what you are doing**. If you are tweaking a `ThingDef`, your chat does not get clogged up with Waylith shader rules or storyteller math—your assistant pulls in just the skill it needs for the task in front of it.

### 7 specialist helpers (subagents)

In hosts that support subagents, Subcore also installs 7 focused helpers your main assistant can call on for specific jobs. Five are strictly **read-only** explorers and auditors, and two can make **tightly scoped edits**:

| Helper | Access | What it does |
| --- | --- | --- |
| `navigator` | Read-only | Explores RimWorld 1.7 C# source and IL to explain how vanilla implements a mechanic, trace callers, or inspect patch targets. |
| `researcher` | Read-only | Searches vanilla and DLC XML defs, checks `ParentName` inheritance, and traces how C# reads def fields. |
| `reviewer` | Read-only | Audits Harmony 3.0 patches, transpilers, and potential conflicts with other installed mods. |
| `triager` | Read-only | Investigates failed test runs, logs, and live crashes to pinpoint the root cause and failing symbols. |
| `publisher` | Read-only | Runs a release pre-flight audit on mod lint, `About.xml`, `Preview.png`, and documentation readiness. |
| `runner` | Scoped edits | Writes and runs deterministic seeded test scenarios under `Scenarios/` and reports pass/fail and TPS metrics. |
| `migrator` | Scoped edits | Runs cross-build RimWorld update impact reports and can apply focused migration fixes for a single mod. |

## How to prompt your AI for great RimWorld mods

You do not need special prompt engineering syntax—plain English works best. The trick is nudging your assistant to **check the real game first** and **verify its own changes** instead of writing from memory.

### Everyday prompts you can copy and paste

Here are six prompts that work well across all supported AI tools:

> **Adding a new item grounded in vanilla XML:**
> "Look up how vanilla survival meals (`MealSurvivalPack`) are defined in RimWorld 1.7, then add a new travel ration that spoils slowly, gives a small mood bonus, and can be cooked at a campfire or stove. Check the XML with preflight before finishing."

> **Checking and testing before you launch the game yourself:**
> "Run preflight on my mod, fix any XML or C# issues you find, then deploy and launch it in a test game and tell me if anything broke on startup."

> **Debugging a gameplay bug in a live colony:**
> "Colonists stop hauling when this mod is active. Check the hauling job and work giver code in RimWorld 1.7, inspect my Harmony patches, and see what is interfering—use a live test game if needed."

> **Checking compatibility against other mods:**
> "Check whether any of my Harmony patches conflict with other mods in my `harmony` profile, and tell me if any transpiler looks fragile."

> **Writing an automated regression test:**
> "Write a seeded scenario that spawns 5 of my custom items, lets colonists use them, saves and reloads the game, and checks that TPS stays healthy and no errors appear in the log."

> **Updating a mod after a RimWorld patch:**
> "Check what changed between the previous RimWorld build and the current one for this mod, list anything that broke in C# or defs, and walk me through the fixes."

### Practical habits that save hours

- **Ask it to check vanilla first.** Saying "look up how vanilla does X first" prompts the assistant to inspect real RimWorld 1.7 XML and C# via `subcore_def` and `subcore_src` before writing a single line.
- **Reach for XML before Harmony.** If something can be done cleanly with a new def or an XPath patch, ask for that first. Pure XML and XPath patches are easier to test with dry-runs and far less likely to conflict with other mods.
- **Let the AI run `preflight` and `test` for you.** Make a habit of ending feature requests with "run preflight and test it in-game." Catching a typo in a def name or a missing Harmony parameter in 15 seconds beats discovering it manually three launches later.
- **Keep tasks focused.** Asking for one clear feature or bug fix at a time—like "add the workbench recipe and test crafting it"—gives much cleaner results than asking for an entire overhaul in one message.

Want to try this end-to-end on a real project? Follow [Your first mod](04-your-first-mod.md).

## Repo instructions (`AGENTS.md`) and T3 Code workspaces

Global skills tell your AI assistant how RimWorld 1.7 and Subcore work in general. A repo-level `AGENTS.md` tells it the specifics of **your** mod—its package ID, layout, whether it is XML-only or C#/Harmony, and the exact commands or tools to use in that repository.

### Managing `AGENTS.md` and host shims

Subcore includes three commands to keep repo instructions compact and accurate:

```bash
# Create AGENTS.md (and host shims) for the current mod folder
subcore agents init

# Refresh the Subcore-managed section later without touching your own notes
subcore agents sync

# Check whether AGENTS.md or its shims have drifted out of date
subcore agents check
```

A few helpful details about how this works:

- **Your custom notes stay safe:** Subcore writes its guidance inside a clearly marked managed block. Anything you write outside that block—like your mod's design rules, lore notes, or naming conventions—is preserved untouched whenever you run `subcore agents sync`.
- **Optional host shims:** Different AI editors look for different instruction filenames. By default Subcore manages `CLAUDE.md`, and you can pass `--shims` with any comma-separated mix of `claude`, `gemini`, `cursor`, or `none` (which creates tiny pointer shims at `CLAUDE.md`, `GEMINI.md`, and `.cursor/rules/subcore.mdc` pointing back to `AGENTS.md`).
- **Multi-mod workspaces:** If you keep several mods in one folder, you can pass `--all` to `sync` or `check` every mod in your configured projects folder, or `--workspace` to generate a workspace-level `AGENTS.md`.

### Setting up T3 Code with `--t3`

If you use [T3 Code](https://t3.codes), you can pass the opt-in `--t3` flag to `subcore new`, `subcore adopt`, `subcore agents init`, or `subcore agents sync`:

```bash
subcore agents init --t3
```

That creates—or non-destructively merges into—a `t3.json` file at your repository root with:

- **Worktree threads enabled by default** (`"defaultThreadEnvMode": "worktree"`), so each T3 Code thread works in its own isolated git worktree.
- **Four ready-to-run project scripts** wired right into T3 Code's UI:
  - **Build & Check** (`subcore check`)
  - **Deploy & Launch** (`subcore deploy --launch`)
  - **Run Scenarios** (`subcore scenario run`)
  - **Hot Reload** (`subcore deploy --watch --hot-reload`)

If you already have a `t3.json` with your own custom settings or scripts, `--t3` keeps all of them intact and only adds any missing Subcore preset scripts (unless you explicitly pass `--overwrite`).

## Working safely in parallel

Modern AI workflows often involve running more than one task at once—for example, testing a Harmony refactor in one T3 Code worktree thread while polishing XML defs or docs in another.

Subcore is designed to keep those experiments cleanly separated:

- **Linked git worktrees work out of the box:** Subcore resolves paths relative to the worktree you are in, so an assistant working in a linked git worktree builds, lints, and deploys *that* branch's files rather than your main checkout.
- **Isolated test profiles protect your real game:** Every test launch runs against Subcore's sandboxed test profiles (`default`, or custom profiles like `harmony` defined in your config), leaving your normal RimWorld saves, Steam Workshop subscriptions, and personal mod list completely untouched.

To learn how profiles, config files, and safety boundaries work—and how to customize them—read [Configuration and safety](07-configuration-and-safety.md). If your AI host is not picking up Subcore's tools or skills after setup, see [Troubleshooting](09-troubleshooting.md), or jump back to the [Complete guide](02-complete-guide.md) for the big picture.
