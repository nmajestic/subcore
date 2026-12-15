---
description: "Quick reference for every Subcore CLI command, global option, MCP tool, and built-in AI prompt."
---

# Command cheat sheet

A single-page reference for Subcore's CLI commands, MCP tools, and built-in AI prompts.

- Run `subcore <command> --help` (or `subcore <command> <subcommand> --help`) to see every option and default.
- Pass `--json` to any command to get a single machine-readable JSON object for scripting.
- Commands that take `<mod>` default to the current directory (`.`), so you can usually omit it while working inside a mod repo.

For step-by-step walkthroughs rather than a quick lookup, start with [Getting started](01-getting-started.md) or the [Complete guide](02-complete-guide.md).

## Global options

These options work on every `subcore` command. See [Configuration and safety](07-configuration-and-safety.md) for how paths and profiles are stored.

| Option | What it does |
| --- | --- |
| `--json` | Print the result as one JSON object instead of human-readable text. |
| `--game-dir <folder>` | Override the RimWorld install folder for this run. |
| `--mods-dir <folder>` | Override the folder where mods are deployed. |
| `--projects-dir <folder>` | Override the folder holding your mod repositories. |
| `--version` | Print the installed Subcore version and exit. |

## CLI commands

### Starting and organizing a mod

See [Your first mod](04-your-first-mod.md) for a walkthrough of scaffolding and project layout.

| Command | What it does |
| --- | --- |
| `subcore new <name>` | Scaffold a new RimWorld 1.7 mod repository (`--template xml`, `csharp`, or `harmony`). |
| `subcore adopt <mod>` | Adopt an existing mod repository into Subcore conventions (creates a `subcore/adopt` branch by default; use `--dry-run` to preview). |
| `subcore agents init <mod>` | Generate a compact, repo-aware `AGENTS.md` and AI host shims for a mod or workspace. |
| `subcore agents sync <mod>` | Refresh managed `AGENTS.md` blocks and host shims while keeping your custom notes intact. |
| `subcore agents check <mod>` | Verify `AGENTS.md` and host shims are up to date (exits non-zero on drift). |
| `subcore config` | Show the folders Subcore uses and where each value came from. |

### Checking, building, and packaging

| Command | What it does |
| --- | --- |
| `subcore format <mod>` | Format the mod's C# code (add `--check` to verify without editing files). |
| `subcore build <mod>` | Build the mod in Release with warnings treated as errors. |
| `subcore test <mod>` | Build the mod and run its C# test suite. |
| `subcore check <mod>` | Verify formatting, shaders, build, tests, and shipped DLLs. Add `--preflight` to run compound XML def, patch, Harmony, and static lint checks in one call. |
| `subcore lint <mod>` | Run static checks on a RimWorld 1.7 mod repo. Add `--fix` to apply safe, deterministic auto-fixes and re-run. |
| `subcore package <mod>` | Build and test the mod, then write a release zip to its `artifacts/` folder. |

### Launching, hot reloading, and logs

See [Live testing and debugging](05-live-testing-and-debugging.md) for the full edit-reload-log loop.

| Command | What it does |
| --- | --- |
| `subcore deploy <mod>` | Build, test, and install the mod into RimWorld's `Mods/` folder. Add `--launch` to restart the test game and print its log, `--hot` for a one-shot XML/texture/C# delta sync, `--watch --hot-reload` to push changes live as you save, or `--all` to deploy every mod in your projects folder. |
| `subcore launch <mod>` | Start an isolated test game with the deployed mod and wait until it finishes loading. |
| `subcore log` | Show errors and warnings from the latest test game, grouped by mod. Use `--full <number>` for a complete stack trace, `--follow` to stream new issues live, or `--since <cursor>` to show only entries added after a previous read. |
| `subcore stop` | Close every running Subcore test game. |

### Exploring RimWorld's code and XML

| Command | What it does |
| --- | --- |
| `subcore index` | Build, inspect (`--status`), or prune (`--prune`) the RimWorld symbol graph and decompile cache. |
| `subcore src find <target>` | Find C# types or members matching a name or DocID. |
| `subcore src type <target>` | Show a compact outline and member list for a type. |
| `subcore src callers <target>` | Find callers of a method or property accessor. |
| `subcore src callees <target>` | Find methods or accessors called by a target. |
| `subcore src refs <target>` | Find field reads, writes, or type references to a symbol. |
| `subcore src overrides <target>` | Find overrides or interface implementations of a member. |
| `subcore src subtypes <target>` | Find subclasses or implementers of a type. |
| `subcore src source <target>` | Show decompiled C# source for a member or an explicit type line range. |
| `subcore def find <query>` | Search RimWorld XML defs by name, type, or text. |
| `subcore def show <target>` | Show a resolved XML def (with inheritance applied). |
| `subcore def fields <def-type>` | List XML-mappable C# fields on a `Def` or class. |
| `subcore def usage <type-field>` | Trace C# code that reads a specific `Def` field. |
| `subcore def refs <def-name>` | Find incoming and outgoing references for a def. |
| `subcore def check <mod>` | Validate a mod's XML defs against RimWorld C# schemas and references. |
| `subcore patch test <target>` | Dry-run XML `PatchOperation` files against loaded defs without launching the game. |

### Harmony 3.0 and compatibility

See [Scenarios and compatibility](06-scenarios-and-compatibility.md) for cross-mod matrix testing.

| Command | What it does |
| --- | --- |
| `subcore harmony il <target>` | Inspect compact IL instructions for a RimWorld method. |
| `subcore harmony patch new <target>` | Generate a Harmony 3.0 C# patch skeleton targeting a method. |
| `subcore harmony patch check <target>` | Validate compiled Harmony patches against the symbol graph. |
| `subcore harmony conflicts <target>` | Detect Harmony patch conflicts against installed mods. |
| `subcore harmony transpile match <target>` | Verify IL match patterns or dry-run compiled Harmony transpilers. |
| `subcore compat <mod>` | Run cross-mod compatibility checks across modlist profiles (`core-only`, `all-dlc`, `harmony`, and custom profiles). |

### Talking to a live game (`subcore link`)

`subcore link` connects to a running RimWorld 1.7 test game over Subcore Link. See [Live testing and debugging](05-live-testing-and-debugging.md) for examples.

**Inspecting the running game:**

| Command | What it does |
| --- | --- |
| `subcore link ping` | Check connectivity and main-thread responsiveness. |
| `subcore link status` | Show high-level game and Subcore Link server status. |
| `subcore link overview` | Summarize the active map, pawns, wealth, and storyteller. |
| `subcore link pawns` | List or inspect pawns on the active map. |
| `subcore link things` | Query things on the active map. |
| `subcore link def <defName>` | Inspect a loaded `Def` or a specific field path on it. |
| `subcore link storyteller` | Inspect storyteller, difficulty, queued incidents, and recent incidents. |
| `subcore link messages` | Read recent in-game messages, letters, and archived notifications. |
| `subcore link patches` | Inspect active Harmony patches in the running game. |
| `subcore link ui-tree` | Inspect open IMGUI windows, widget bounds, and layout warnings. |
| `subcore link perf` | Sample live TPS, tick-list counts, memory usage, and optional per-method timings. |
| `subcore link inspect <path>` | Walk a live C# object graph path with strict depth, item, cycle, and byte caps. |
| `subcore link eval <expr>` | Evaluate a safe, read-only C# expression on RimWorld's main thread. |
| `subcore link trace <target>` | Attach a temporary, auto-unpatching Harmony tracepoint to a method. |
| `subcore link capabilities` | Query runtime C# hot-reload capabilities and loaded assemblies. |

**Acting on the game and hot reloading:**

| Command | What it does |
| --- | --- |
| `subcore link spawn <defOrKind>` | Spawn a thing or pawn on the active map. |
| `subcore link incident <defName>` | Trigger an `IncidentDef` on the active map. |
| `subcore link time` | Pause, change game speed, or advance a fixed number of simulation ticks. |
| `subcore link pawn <idOrName>` | Perform a test action on a pawn. |
| `subcore link dev-action <name>` | List or invoke a parameterless RimWorld `[DebugAction]`. |
| `subcore link save-reload` | Save the current game and reload it to verify round-trip serialization. |
| `subcore link reload-xml <mod>` | Hot-reload XML defs and textures into the running game. |
| `subcore link reload-csharp <mod>` | Emit a Roslyn Edit-and-Continue C# delta and apply it live. |

### Screenshots, scenarios, and saves

See [Scenarios and compatibility](06-scenarios-and-compatibility.md) for writing scenario files, and [Live testing and debugging](05-live-testing-and-debugging.md) for visual captures and replaying bug-report `.rws` saves.

| Command | What it does |
| --- | --- |
| `subcore capture windows` | List currently open RimWorld windows. |
| `subcore capture screen` | Capture the full game screen to a PNG file. |
| `subcore capture window <window>` | Capture a specific open RimWorld window to PNG. |
| `subcore capture def <defName>` | Render a `ThingDef` or `PawnKindDef` preview to PNG. |
| `subcore capture map` | Capture the current map view to PNG. |
| `subcore scenario validate <file>` | Validate a scenario file and print its resolved settings. |
| `subcore scenario run <file>` | Run a deterministic seeded scenario against RimWorld over Subcore Link. |
| `subcore save inspect <file>` | Stream-parse an `.rws` save file into a compact forensic summary. |
| `subcore save replay <file>` | Replay an `.rws` save inside an isolated Subcore test profile. |

### Updates, docs, and shipping

| Command | What it does |
| --- | --- |
| `subcore diff builds` | List available indexed RimWorld builds. |
| `subcore diff code <from-build> <to-build>` | Diff C# types and members between two indexed RimWorld builds. |
| `subcore diff defs <from-build> <to-build>` | Diff XML defs between two indexed RimWorld builds. |
| `subcore diff impact <from-build> <to-build> <mod>` | Analyze how build changes affect one mod (or all project mods). |
| `subcore docs <mod>` | Validate, update metadata, and sync mod documentation (`--check` validates without writing). |
| `subcore publish <mod>` | Validate, bump version, stage, and package a mod for release (use `--dry-run` to preview). |

### Installing and maintaining Subcore

See [Getting started](01-getting-started.md) and [Troubleshooting](09-troubleshooting.md) if `subcore doctor` flags a missing dependency or host issue.

| Command | What it does |
| --- | --- |
| `subcore install` | Register Subcore plugins and MCP servers with detected AI hosts. Add `--print-mcp-json` to print a generic MCP config snippet without touching host files. |
| `subcore doctor` | Check AI host registrations, Subcore paths, and system prerequisites. |
| `subcore update` | Check for (`--check`) or install a newer Subcore release. |
| `subcore uninstall` | Remove Subcore plugins and MCP registrations from AI hosts (add `--purge` to also delete Subcore's `config.json`). |

## MCP tools

When you use an AI assistant with Subcore, it talks to Subcore through these 14 MCP tools. See [Working with AI assistants](03-working-with-ai-assistants.md) for how assistants combine them, and [Configuration and safety](07-configuration-and-safety.md) for safety boundaries.

| Tool | Access | What it does |
| --- | --- | --- |
| `subcore_status` | Read-only | Reports Subcore version, resolved paths, active test game status, and background operation progress. |
| `subcore_config` | Makes changes | Reads or updates Subcore paths and test modlist profiles. |
| `subcore_dev` | Makes changes | Runs the core dev loop: build, test, format, check, deploy, launch, stop, modlist inspection, and hot sync. |
| `subcore_log` | Read-only | Reads test-game errors and warnings (compact summary, incremental delta via cursor, full stack trace by entry ID, or `.rws` save inspection). |
| `subcore_src` | Read-only | Queries the RimWorld C# symbol graph and decompiled source (`find`, `type`, `callers`, `callees`, `refs`, `overrides`, `subtypes`, `source`). |
| `subcore_def` | Read-only | Searches, resolves, inspects fields/references, and validates RimWorld XML defs. |
| `subcore_verify` | Read-only | Runs offline verification gates: compound `preflight`, XML `patch_test`, static `lint`, cross-mod `compat`, and `docs_check`. |
| `subcore_harmony` | Read-only | Inspects method IL, generates Harmony 3.0 patch skeletons, validates patch targets, checks mod conflicts, and tests transpiler patterns. |
| `subcore_link_read` | Read-only | Reads live RimWorld state over Subcore Link: overview, pawns, things, defs, storyteller, messages, patches, UI tree, TPS, object inspection, read-only eval, and temporary traces. |
| `subcore_link_act` | Makes changes | Triggers live test actions in RimWorld (spawn, incident, time, pawn actions, debug actions, save-reload) and runs XML or C# hot reload. |
| `subcore_capture` | Read-only | Captures live PNG screenshots of the screen, open windows, rendered defs, or the map. |
| `subcore_scenario` | Makes changes | Validates or runs deterministic seeded RimWorld scenarios over Subcore Link. |
| `subcore_diff` | Read-only | Lists indexed RimWorld builds and diffs C# code, XML defs, and mod migration impact between builds. |
| `subcore_project` | Makes changes | Scaffolds new mods, adopts existing repos, syncs docs or `AGENTS.md`, and prepares release staging/publishing. |

## Built-in AI prompts

Subcore bundles 8 prompts (exposed as slash commands in supported AI hosts). Two of them—`adopt` and `publish`—are **user-only**, meaning the assistant will not invoke them on its own; you trigger them explicitly when you are ready.

| Prompt | Who can invoke it | What it does |
| --- | --- | --- |
| `/test` | You or AI | Deploy and launch the current RimWorld 1.7 mod in an isolated test game and report its errors. |
| `/scenario` | You or AI | Validate and run a deterministic RimWorld scenario YAML file and report assertions and TPS. |
| `/new` | You or AI | Scaffold a new RimWorld 1.7 mod repository from a template and verify it with lint. |
| `/docs` | You or AI | Validate or sync Starlight documentation for a mod. |
| `/migrate` | You or AI | Compare two indexed RimWorld builds and analyze migration impact on your mod. |
| `/tutorial` | You or AI | Walk through RimWorld 1.7 modding with Subcore (`setup`, `xml`, `harmony`, `live`, or `publish`). |
| `/adopt` | User-only | Preview and adopt an existing RimWorld mod repo into Subcore conventions on a dedicated branch. |
| `/publish` | User-only | Run strict pre-publish checks and stage a versioned Workshop release (defaults to dry-run). |

If a command behaves unexpectedly or fails to connect to RimWorld, check [Troubleshooting](09-troubleshooting.md).
