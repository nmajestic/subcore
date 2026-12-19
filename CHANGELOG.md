# Changelog

All notable changes to Subcore are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.9.3] - 2026-12-18

Visual identity release adding the Link Bridge logo package, `Subcore.Link` mod preview image, and refreshed README and docs branding. No CLI commands, MCP tools, or wire formats changed.

### Added

- **Link Bridge logo package (`docs/assets/`):** Added transparent dark, light, and `currentColor` monochrome SVG emblems, horizontal and stacked lockups, a `512x512` PNG icon, and the deterministic `scripts/generate-logo.py` generator with `--verify`.
- **`Subcore.Link` preview image:** Shipped a 16:9 `About/Preview.png` inside `Subcore.Link` (`link/About/Preview.png`) so the bundled helper mod displays a clean preview in RimWorld's mod manager.

### Changed

- **README and documentation headers:** Updated `README.md` and `docs/01-getting-started.md` with theme-aware dark and light Subcore logo headers, and documented `scripts/generate-logo.py --verify` in `CONTRIBUTING.md`.

## [1.9.2] - 2026-12-18

Reliability, safety, and maintainability release. No new CLI commands, MCP tools, or wire formats were added.

**After updating:** restart running assistants and any running test game.

### Fixed

- **File and SQLite safety:** Added SQLite busy timeout, hardened `subcore docs` slug validation and `subcore publish` output checks, made `subcore update` roll back cleanly on failure, prevented `git` stdout/stderr deadlocks during `adopt` and `new`, and switched host, config, scaffold, docs, PNG, and changelog writes to shared atomic UTF-8 file helpers.
- **Diff, impact, and defs accuracy:** Fixed greedy rename pairing and `protected internal` formatting in code diffs, removed truncation from `subcore impact`, stopped historical `defs.db` databases from being overwritten, and fixed `loadedFromDb` handling in mod compatibility checks.
- **Harmony, transpiler, and hot reload:** Fixed trailing `...` wildcard out-of-range indexing and added memoized backtracking in transpiler matching, preserved cached conflict scan warnings, qualified `[HarmonyInfix]` keys with the outer target, prevented mod `Console.WriteLine` output from corrupting transpiler dry-run JSON, kept PE metadata readers alive across C# hot-reload deltas, caught field type and `static` modifier changes as rude edits, and checked `gamePid` before diffing files in smart sync.
- **Live Link and runtime lifecycle:** Fixed recursive call tracing by switching `LiveTraceEngine` to per-invocation Harmony `__state`, attached event handlers before `LinkClient` starts reading, stopped `GameProcesses.Find` from acquiring the profile lock during PID scans, switched `GameStopper` to incremental crash-log scanning with async stop support, drained queued Link commands on destroy, restored screen size when `OffscreenRenderer` is destroyed early, and cleaned up `XmlHotReloadOperation` and `ScreenshotCaptureOperation` on cancellation.
- **Scenarios, CLI, and MCP error handling:** Surfaced `ReadLogCounts` failures instead of reporting zero errors, stopped `subcore diff` from swallowing `SubcoreException` on missing def databases, handled cancellation and timeouts cleanly across `capture`, `scenario`, and `save`, wrapped `subcore_status` in `McpErrors.IsExpected`, fixed the `Dispose()` vs `StartWorker()` race in `BackgroundOperations`, and unsubscribed `CancelKeyPress` handlers cleanly.

### Internal

- Reduced `src/` from 99,870 to 99,001 LOC (-869 net lines) across 187 files by extracting shared helpers (`AtomicFile`, `PathHelpers`, `XmlHelpers`, `DefDatabaseSchema`, `DecompileResolver`, `HarmonySymbolHelpers`, `HarmonyConflictEvaluator`, `HarmonyWorkflowHelpers`, `HarmonyReflectionBridge`, `McpPathValidation`, `Providers`, `ManagedBlockFile`, `ScaffoldDefaults`, `ConfigSyncService`), collapsing JSON scenario parsing onto the YAML path, switching `SaveInspector` trimming to binary search, and removing dead code.
- Enabled `CA1869`, `IDE0051`, `IDE0052`, and `IDE0059` as Release `-warnaserror` guardrails in `.editorconfig`, isolated `SemanticLintTests` with `[NonParallelizable]`, matched release CI to main CI with the eval harness self-test and test hang-timeout flags, and cleaned prose across skills, agents, and eval docs.
- Added regression tests covering file safety, diff/impact/defs, Harmony conflicts and transpilers, C# hot reload, recursive tracing, scenario parsing/log errors, CLI cancellation, `StatusTool` errors, and `BackgroundOperations` disposal.

## [1.9.1] - 2026-12-17

Fixes for live game actions and for screenshots of hidden test games. Version 1.9.0 was never released on its own, so this update also brings everything listed under 1.9.0.

**After updating:** restart running assistants and any running test game.

### Added

- **Draft and undraft pawns:** `subcore link pawn <name> --draft` and `--undraft` now work. MCP `subcore_link_act` and scenario `pawn` steps accept `draft` and `undraft` too.
- **Set how severe a health condition starts:** `--severity` now works with `--action add_hediff`, and MCP and scenarios have a matching `severity` parameter.
- **Incidents that follow the normal rules:** `subcore link incident <name> --no-force` runs an incident only if the game would allow it right now, and says so when it does not. In MCP, pass `force=false`.

### Changed

- **Incidents are forced by default everywhere:** This is how they already behaved, but the options now say so. `--force` is still accepted. Scenario steps with `forced: false` were ignored before and now skip incidents that the game would not allow.
- **Pawn options must fit the action:** Options that do not belong to the chosen action now give an error instead of being ignored.
- **Window captures need a drawn interface:** `subcore capture window` in a hidden game now explains that you need `--window virtual` or `--window visible`.

### Removed

- **`--job`, `--x`, and `--z` on `subcore link pawn`:** They never did anything.

### Fixed

- **Blank pictures from hidden games:** `subcore capture map` and `subcore capture screen` now show the real map when the game window is hidden. The interface is not in the picture. If nothing could be drawn, you get an error instead of a blank image.
- **Spawning animals:** `subcore link spawn Muffalo` and other animals work instead of failing with an internal error. `subcore link spawn Human` spawns a colonist.

## [1.9.0] - 2026-12-16

A reliability and safety release. Live game calls, file locks, background builds, and MCP tools fail less and explain more, and assistants get correct instructions for every tool.

**After updating:** restart running assistants and any running test game. If you call the MCP tools from your own scripts, read **Changed** first: `adopt`, `new`, `docs_sync`, and `subcore_capture` behave differently. Scenario files now go through a stricter YAML parser.

### Added

- **Tool parameters explain themselves:** Parameters on the 8 largest MCP tools now say what they do and which action needs them. This makes the tool list about 5 KB larger.
- **Health conditions from MCP:** `subcore_link_act` has a new `hediff` parameter. Without it, `add_hediff` and `remove_hediff` could never work from MCP.
- **More YAML in scenarios:** Anchors, aliases, merge keys, block text, and `{a: 1}` maps now work.
- **`t3` option for MCP `new`:** It creates a `t3.json`, like `subcore new --t3`.
- **Skipped assemblies are reported:** `subcore index` and `subcore_src` now list assemblies they could not read instead of leaving them out silently.

### Changed

- **MCP `adopt` previews first:** `dry_run` now defaults to `true`. Pass `dry_run=false` to write files.
- **MCP `new` matches `subcore new`:** The default template is `xml` (was `csharp`), the author falls back to your system user name, and the folder uses the mod name (was lowercase with dashes). `dir` is now the parent folder, so the mod is created in `<dir>/<name>` instead of directly in `dir`.
- **MCP `docs_sync` uses your configured site:** Without `site`, it now syncs to the `docs_site_path` from your config.
- **`subcore_capture` only writes PNG files in safe places:** `out_path` must end in `.png` and be inside your projects folder or the capture cache. Set `SUBCORE_ALLOW_OUTSIDE_PROJECTS=1` to allow other folders.
- **Honest tool safety hints:** `subcore_capture` and `subcore_link_read` are no longer marked read-only, because they can write files or run code in the game. Your assistant may ask for approval more often.
- **Stricter scenario files:** Duplicate keys, quoted numbers or booleans, `NaN` or infinite values, and files with more than one YAML document are now errors, and so is an empty `seed:`. Very deep or very large files are rejected too. Put quotes around text that contains `: ` or starts with a special character such as `@`, `%`, `*`, `>`, `|`, `{`, `!`, or `&`. Inside double quotes, a backslash is now an escape, so write Windows paths in single quotes.
- **`subcore deploy --hot` works with `--watch`:** `--hot-reload` still works but is no longer listed in the help.

### Fixed

- **Live game connection:** A timed-out call no longer keeps a CPU core busy, and closing the connection during a call no longer causes random errors. A request that was only partly sent now closes the connection instead of corrupting the next request.
- **File locks:** Waiting for a lock now stops after 5 minutes, and the error names the lock. On Windows, only real "file in use" errors are retried.
- **Wrong tool calls in skills and agents:** Skills and helper agents no longer tell assistants to use parameters that do not exist. A new test checks every example against the real tools.
- **MCP server under load:** Builds and launches no longer block other calls, stuck `dotnet` processes are stopped, and background operations always report how they ended.
- **Windows:** `subcore launch` and `subcore deploy --launch` no longer keep the caller waiting until the game closes when their output is captured. MCP calls that run `git` or `dotnet`, such as `adopt`, no longer hang. Files that are not valid assemblies are no longer left locked after a scan.
- **Large source queries and conflict scans:** Queries with many results no longer hit the SQLite parameter limit, and the Harmony scan cache has a size limit.
- **`subcore lint` false alarms:** Code checks now resolve the real type behind a name, so your own class with the same name as a RimWorld class is no longer mistaken for it. Base classes found through `<Using>` items in project files are recognized too.
- **`subcore link eval`:** Passing something other than a lambda to `Where`, `Select`, and similar calls now gives a clear error.
- **Release pipeline:** Closed a way to run shell commands through workflow inputs, limited workflow permissions, and added a Windows check of `subcore update` before each release.
- **Documentation:** Corrected platform support, quick start, supported AI tools, and older changelog entries.

### Internal

- The in-game mod and the CLI now share one copy of the live-call protocol, and tests check both sides against it.
- The largest source files are split up, and repeated helpers are merged.
- More tests run on Windows, using a stand-in game program. The eval suite has stricter checks and can repeat each task.

## [1.8.2] - 2026-12-16

A second template for people with both Claude and Antigravity plans, made for a larger Claude plan.

### Added

- **Claude Max + Antigravity template:** Fable plans and reviews, Neon writes and migrates code, Opus handles design and art, and Hydrogen looks things up at `medium` thinking. Every role has a backup from the other plan, and `reviewer` never shares a model with `implementer`, even when both are on their backups. **Claude + Antigravity** is still the suggested default.

## [1.8.1] - 2026-12-16

Assistants now use the model you chose for each role, parallel work covers small tasks too, and there is a new template for Claude and Antigravity plans.

**After updating:** run `subcore install`, refresh each mod's `AGENTS.md` with `subcore agents sync <mod>`, and restart running assistants. `subcore agents sync --all` does every mod in your projects folder at once; it also creates missing files and writes MCP instructions, so add `--mode cli` or `--mode both` if you use those.

### Added

- **Claude + Antigravity template:** Opus designs and reviews, Neon codes, and Hydrogen looks things up. Every role has a backup from the other plan, except `reviewer`, whose backup is Sonnet so the model that wrote the code does not review it. It is first in the list and the suggested default whenever both providers are set up, even if Codex is too.

### Changed

- **Parallel work always splits:** When it is on, assistants are told to split every task across subagents, small ones too, and to do only single steps themselves. It is still opt-in and off by default.
- **Generated `AGENTS.md` names the role to use:** It no longer says to delegate only heavy work. It now says to use the role that fits, never a generic agent.

### Fixed

- **Role models never reached Claude Code:** The role list was only in the `AGENTS.md` files for Codex and Gemini. The MCP server instructions now carry it to every assistant.
- **Roles set to another provider lost their model:** The generated agent file dropped the model without saying so, and the role ran on its fallback or on the session's own model. Agent files now name the real target and say to start it with `delegate_task`, T3 Code's tool for starting another provider's model. Without T3 Code, the fallback still applies.
- **Thinking levels were missing from Claude agent files:** They now get `effort:` as well as `model:`. `ultrathink` becomes `max`.
- **`subcore config roles` says when to restart:** Like `subcore config parallel`, it now tells you when running assistants need a restart to see a change.

## [1.8.0] - 2026-12-16

Model dropdowns that work on any machine, an option to let assistants split work on their own, a `textures` skill rebuilt from vanilla art, and a fix for the `subcore update` crash.

### Added

- **Parallel work option (`subcore config parallel`):** Opt-in setting (`models.parallel`, off by default, `2`–`16` subagents with default `4`) that tells assistants to split independent tasks across subagents without being asked while keeping builds, deploys, launches, and scenario runs one at a time. Works even with model routing off and supports per-mod `--mod` / `inherit` overrides.
- **Built-in model dropdowns in `subcore config`:** The config screen's model dropdowns use a built-in model list that works without other tools installed, add models found in Codex, OpenCode, and T3 Code files on the same machine, and offer **Type a model ID…** for anything else.

### Changed

- **Rebuilt model plan templates:** Templates now offer a model choice per job from a dropdown, use current model IDs, and include a **Custom** plan that starts with every job empty.
- **Textures skill redesigned from vanilla art:** Rewrote the `textures` skill from measurements of the Core and DLC textures. It now has a style sheet each for items and buildings, pawns, icons, terrain and effects, and storyteller portraits. Shape sheets give the exact outlines that vanilla reuses, such as the head in ability icons, crates, gun parts, beds, benches, and pawn bodies, so new art fits beside it. Storyteller portraits come with a small renderer for body, arms and hands, so a raised arm has a real shoulder, elbow, and wrist and smooth shading. Tested SVG recipes and a proof-sheet step complete it.
- **`artist` helper can use the shell:** It needs `Bash` to render SVG drawings to PNG.

### Fixed

- **`subcore update` crashed after installing the new version:** It replaced its own file and then failed with `Could not load file or assembly 'System.Console'`, so AI tools kept the old skills. It now finishes, and the new version refreshes the AI tools itself. The fix applies to updates started from this version on: if updating from an older version crashes, run `subcore install` once afterwards.
- **`subcore update` reports manual steps properly:** When one AI tool only needs a manual step, the update now says which step is left instead of reporting that the refresh failed. A real failure is now explained in plain words instead of raw JSON.
- **Parallel setting and invalid model routing:** A mistake in an alias or role no longer makes running assistants ignore the parallel work setting too. `subcore config parallel` now also says when running assistants need a restart.
- **`AGENTS.md` says when something was left out:** If model routing does not fit in the managed block, `subcore agents sync`, `subcore agents check` and `--sync` now warn about it.
- **Model list reads more files:** `opencode.jsonc`, comments and trailing commas are accepted, and one repeated key no longer hides a whole file. The config screen says when a file could not be read.
- **Config screen:** Changing an alias's model no longer clears a name you are typing, template dropdowns are reachable on small terminals, and the screen no longer looks for installed AI tools on every redraw.
- **Clearer `subcore doctor` messages for model settings:** They now say what is wrong, what happens because of it, and which command fixes it.
- **`gemini-4-hydrogen` without a tier on Antigravity:** It now maps to Antigravity's fast tier instead of its pro tier.
- **Directional mask names in the `textures` skill:** The guide now gives `X_southm.png`. The old `X_south_m.png` form is never loaded by the game.
- **Test suite touched the real home folder:** CLI tests now run with their own `HOME`, so they no longer uninstall Subcore from the developer's AI hosts.

## [1.7.0] - 2026-12-15

Interactive `Hex1b` configuration TUI (`subcore config` and `subcore config --mod <path>`) with smart non-interactive fallback for scripts/CI/AI agents, 4 global configuration tabs (`Model Roles`, `Paths`, `Test Profiles`, `AI Hosts`), per-mod `subcore.json` editing, and one-key host/`AGENTS.md` sync.

### Added

- **Interactive `Hex1b` Config TUI Shell & Smart TTY Dispatch (`ENG-1039`):** Added `subcore config` full-screen `Hex1b` TUI on interactive TTYs with automatic fallback to `subcore config show` when piped or passed `--json`, while keeping `subcore config show` always non-interactive. Added `Tab`, `Alt+Left`/`Alt+Right` and `1`–`4` tab switching, `s`/`Ctrl+S` atomic save, `S` Save & Sync, `q`/`Ctrl+Q` unsaved-changes quit prompt, and `Ctrl+C` clean terminal restoration.
- **Paths & Test Profiles TUI Tabs (`ENG-1040`):** Added the `Paths` tab (`game_dir`, `mods_dir`, `projects_dir`, `docs_site_path`, `ignore_projects`) with resolved source badges (`auto-detected`, `env`, `config.json`), one-key reset-to-auto-detect, and live RimWorld 1.7 `GameInstall.Read` validation (version + Steam build); plus the `Test Profiles` tab for creating, renaming, and deleting `profiles` with inline naming validation and editing `mods` package IDs via a `mods_dir` picker or manual entry.
- **Model Roles TUI Tab (`ENG-1041`):** Added the `Model Roles` tab with opt-in `models.enabled` toggle (default `false`), user-triggered AI plan-combo starter templates annotated against detected providers, Aliases editor with referential-integrity warnings, Roles table for all 11 built-in + custom roles (`architect` enforced read-only), per-role thinking level (`effort`) picker (`none|low|medium|high|xhigh|max|ultrathink` + alias default), fallback editor, and live provider/fallback diagnostics.
- **AI Hosts Tab & Per-Mod `subcore.json` TUI Mode (`ENG-1042`):** Added the `AI Hosts` tab inspecting all 9 supported AI hosts with detection and bundle sync/drift status, `mcp_command` and per-host `binary`/`plugin_dir`/`config_file` overrides with reset-to-default, and one-key **Save & Sync Hosts** (`S`); plus `subcore config --mod <path>` for editing `folder`, `solution`, `extra_files`, `docs_slug`, `test_profile`, and per-mod `models` overrides (with inherited global defaults) and `AGENTS.md` sync.
- **Documentation & Changelog Updates (`ENG-1043`):** Updated `docs/01-getting-started.md`, `docs/07-configuration-and-safety.md`, `docs/08-command-cheat-sheet.md`, `README.md`, and `CHANGELOG.md` for `v1.7.0`.

## [1.6.0] - 2026-12-15

Opt-in role-based model routing with per-role thinking levels, 4 new specialist roles (`architect`, `implementer`, `designer`, `artist`) + broadened `reviewer`, lazy-loaded RimWorld 1.7 `textures` skill, `subcore config roles` CLI, read-only `subcore_config` MCP inspection, and `subcore doctor` provider/fallback/sync-drift diagnostics.

**Not tagged:** 1.6.0 has no Git tag or release of its own. It first shipped in 1.7.0, so its comparison link covers that release.

### Added

- **Opt-In Role Routing & Per-Role Thinking Levels (`ENG-1032`):** Added opt-in `models` schema (`enabled`, `aliases`, `roles`, `fallback`, per-role `effort` thinking levels including shared-alias overrides, `read_only` enforcement on `architect`, built-in 11-role registry, and per-mod `subcore.json` overrides with `mod > global > inherit` deterministic resolution).
- **11-Role Specialist Roster (`ENG-1033`):** Added 4 new specialist subagents (`architect` read-only, `implementer`, `designer`, `artist`), broadened `reviewer`, and updated the managed `AGENTS.md` 11-role roster.
- **Multi-Host Role Compilation (`ENG-1034`):** Compiled configured role routing in `subcore install` and `subcore agents sync` across Claude Code/Desktop (`model:` frontmatter), T3 Code (`delegate_task` Role Routing tables with `thought_level`/`effort` mapping), Antigravity, OpenCode (`agent.subcore-*`), Codex CLI, and repo `AGENTS.md` with off-by-default zero-overhead parity.
- **Scriptable `subcore config roles` CLI & Read-Only MCP Inspection (`ENG-1035`):** Added `subcore config show` and `subcore config roles show|enable|disable|set|alias|reset` (`--thinking`/`--effort`, `--mod`, `--sync`, `--json`) alongside read-only `models` inspection in `subcore_config(action="get")` with zero MCP schema growth.
- **RimWorld 1.7 `textures` Skill (`ENG-1036`):** Added the lazy-loaded RimWorld 1.7 `textures` skill and `references/rimworld-textures.md` guide synced across Claude Code, Antigravity, and T3 Code.
- **Provider, Fallback & Sync-Drift Diagnostics (`ENG-1037`):** Extended `subcore doctor` with provider availability (`HostDetector` + T3 Code `providerInstances`), fallback warnings, and host/repo sync-drift checks.
- **Docs, Starter Recipes & `v1.6.0` Token-Budget Audit (`ENG-1038`):** Updated documentation, added AI plan-combo starter recipes (`docs/07-configuration-and-safety.md`), bumped version to `1.6.0`, and verified the token-budget CI audit (`14` MCP tools, `ListToolsAsync < 14,500 B`, `ServerInstructions < 1,400 B`, `AGENTS.md < 3,200 B`).

## [1.5.0] - 2026-12-15

Public release consolidating milestones `v1.1.0` through `v1.3.0` (Windows `x64`, T3 Code support, live C# hot reload, live inspector/eval/trace, TPS/method profiling, `.rws` save forensics, Roslyn semantic lint + `--fix`, cross-mod compatibility matrices, and `AGENTS.md` management) alongside a complete, human-friendly documentation rebuild for `docs.nmajestic.com`.

### Changed

- **Rebuilt Documentation & Complete Guide (`#30`):** Replaced legacy docs with a fresh `README.md` and 9 numbered Starlight-ready guides under `docs/` (`01-getting-started.md` through `09-troubleshooting.md`), including `02-complete-guide.md`, updated for Linux + Windows and all 9 supported AI hosts.
- **Version Alignment:** Bumped Subcore (`Directory.Build.props`) and `Subcore.Link` (`LinkMarkers.LinkVersion`) to `1.5.0`.

## [1.3.0] - 2026-12-15

First-class T3 Code host support, cross-provider Subcore skills/rules/subagents delivery, linked git worktree boundary validation, opt-in `t3.json` repo presets, and automated `--host t3-code` evaluations.

**Not tagged:** 1.3.0 has no Git tag or release of its own. It first shipped in 1.5.0, so its comparison link covers that release.

### Added

- **T3 Code Host Registration & Diagnostics (`ENG-1027`):** First-class `HostKind.T3Code` support in `subcore install`, `doctor`, and `uninstall` for Linux and Windows (`T3CODE_HOME` / `<baseDir>/userdata/settings.json`), writing canonical `stdio` transport entries with timestamped `.bak` backups and `hosts.t3_code` path overrides.
- **Cross-Provider Skills, Rules & Subagents Delivery (`ENG-1028`):** Manifest-tracked portable Subcore bundle synced across T3 Code providers (`antigravity`, `claudeAgent`, `codex`) so isolated Antigravity profiles and sibling drivers receive all 24 skills, lazy references, managed `AGENTS.md` blocks, and 7 specialist subagents, plus duplicate-MCP deconfliction (omitting Claude `.mcp.json` when T3 Code owns `subcore`) and `disabledAgentMcpServers` diagnostics in `subcore doctor`.
- **Linked Git Worktrees, Gateway `cwd`/`roots` & Parallel Concurrency (`ENG-1030`):** Bidirectional `gitdir` validation in `ProjectsBoundary` for linked git worktrees against `projects_dir` and `ignore_projects`, MCP Gateway `cwd` / MCP `roots` mod resolution with explicit-`mod` guidance, and hardened parallel-thread concurrency and `TestProfile` lock diagnostics.
- **Opt-In `t3.json` Preset & Visual Capture Polish (`ENG-1029`):** `--t3` flag on `subcore new`, `subcore adopt`, `subcore agents init`, and `subcore agents sync` for non-destructive `t3.json` generation (with `--overwrite` support), alongside T3 Code visual capture polish.
- **Automated `--host t3-code` Evals & Runbook (`ENG-1031`):** Added `--host t3-code` support to `evals/Subcore.Evals` using isolated `--base-dir` `with-subcore`/`without-subcore` modes and documented T3 Code workflows in `evals/gui-runbook.md`, the install and configuration docs (now `docs/01-getting-started.md` and `docs/07-configuration-and-safety.md`), and `README.md`.
- **Token-Budget Discipline:** Preserved zero new top-level MCP tools (14 total), `ListToolsAsync < 14,500 B`, `ServerInstructions < 1,400 B`, and `AGENTS.md < 3,200 B`.

## [1.2.0] - 2026-12-14

Live C# debugging & profiling, streaming `.rws` save forensics, Roslyn semantic RimWorld 1.7 lint rules + `--fix`, headless visual/UI layout inspection, cross-mod compatibility matrices, and Windows `x64` support.

**Not tagged:** 1.2.0 has no Git tag or release of its own. It first shipped in 1.5.0, so its comparison link covers that release.

### Added

- **Live C# Inspector, Eval & Harmony Tracepoints (`ENG-1018`):** `subcore link inspect|eval|trace` and `subcore_link_read(action="inspect"|"eval"|"trace")` with cycle detection, depth/item caps, and `< 4 KB` payload caps.
- **Per-Mod/Method Live TPS & Allocation Profiler (`ENG-1019`):** Opt-in zero-idle-overhead `subcore link perf --profile-methods` / `subcore_link_read(action="perf", profile_methods=true)` plus scenario performance assertions (`max_method_ms`, `max_alloc_bytes_per_tick`, `min_tps`).
- **Streaming `.rws` Save Forensics & Replay (`ENG-1020`):** `subcore save inspect` / `subcore save replay` and `subcore_log(save_file=...)` using `XmlReader` (`DtdProcessing.Prohibit`) with `< 4 KB` bounded summaries and isolated profile replay.
- **Roslyn Semantic Lint Rules & Safe `--fix` (`ENG-1021`):** Static Roslyn checks for per-tick allocations, un-scribed `IExposable`/`ModSettings` fields, `[DefOf]` hygiene, Harmony 3.0 footguns, and untranslated UI strings, plus deterministic `subcore lint --fix`.
- **Headless Capture Fallback & Live IMGUI UI Tree (`ENG-1022`):** Offscreen `RenderTexture` fallback + Linux `--window virtual` (`xvfb-run`) support and `subcore link ui-tree` / `subcore_link_read(action="ui_tree")` with overlap/clipping diagnostics.
- **Cross-Mod Compatibility Matrix (`ENG-1023`):** `subcore compat` / `subcore_verify(action="compat")` validating `LoadFolders.xml` conditionals, `MayRequire`, `PatchOperationFindMod`/XPath no-ops, and static Harmony conflicts across named profiles with deduplicated output.
- **Windows `x64` Platform Support & Cross-Platform Pipeline (`ENG-1024`):** Windows Steam/LocalLow/host-config paths, `RimWorldWin64.exe` process lifecycle, Windows `.zip` self-updater, `scripts/install.ps1`, and `ubuntu-latest` + `windows-latest` CI/release matrices.
- **Token-Budget Gate (`ENG-1025`):** Zero new top-level MCP tools across `v1.1.0` and `v1.2.0`; `ListToolsAsync < 14,500 B`, `ServerInstructions < 1,400 B`, and `< 4 KB` bounded outputs enforced across all live diagnostics.

## [1.1.0] - 2026-12-14

Workflow-driven `AGENTS.md` setup, sub-second C# hot reload in CLI/MCP, compound token-efficient verification/log/source operations, and expanded AI host support.

**Not tagged:** 1.1.0 has no Git tag or release of its own. It first shipped in 1.5.0, so its comparison link covers that release.

### Added

- **Workflow-Driven `AGENTS.md` (`ENG-1013`):** `subcore agents init|sync|check` (`--mode`, `--shims`, `--workspace`, `--all`) with repo-aware tailoring (`< 3,200 B` UTF-8 budget), non-destructive managed blocks, host shims (`CLAUDE.md`, `GEMINI.md`, Cursor rules), shared reuse in `subcore new` / `subcore adopt`, and `subcore_project(action="agents_sync"|"agents_check")`.
- **C# Hot Reload & Smart Delta Sync (`ENG-1014`):** `subcore link reload-csharp`, `subcore deploy --hot`, `subcore_link_act(action="reload_csharp")`, and `subcore_dev(action="sync")` with per-session Roslyn EnC baseline chaining and automatic restart fallback on rude edits.
- **Compound Preflight, Log Cursors & Batched Source Queries (`ENG-1015`):** `subcore check --preflight` / `subcore_verify(action="preflight")`, incremental log cursors (`subcore log --since`, `subcore_log(since=...)`), and batched multi-target `subcore src` / `subcore_src` queries (`find`, `type`, `refs`).
- **Expanded Host Installer & Claude Rules Parity (`ENG-1016`):** First-class `subcore install` / `doctor` / `uninstall` support for Codex CLI, Cursor, OpenCode, and VS Code, `subcore install --print-mcp-json`, and `rules/AGENTS.md` parity in the Claude Code plugin bundle.
- **Pure C# Tooling & Token-Budget Discipline (`ENG-1017`):** Migrated reference-doc generation (`scripts/gen-reference-docs.cs`) and the eval harness (`evals/Subcore.Evals`) to .NET 10 C# (zero Python files), compacted MCP tool schemas with zero new top-level tools (`ListToolsAsync < 14,500 B`), and preserved > 6% headroom for `v1.2.0`.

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

[Unreleased]: https://github.com/nmajestic/subcore/compare/v1.9.3...HEAD
[1.9.3]: https://github.com/nmajestic/subcore/compare/v1.9.2...v1.9.3
[1.9.2]: https://github.com/nmajestic/subcore/compare/v1.9.1...v1.9.2
[1.9.1]: https://github.com/nmajestic/subcore/compare/v1.8.2...v1.9.1
[1.9.0]: https://github.com/nmajestic/subcore/commit/dffdfe6
[1.8.2]: https://github.com/nmajestic/subcore/compare/v1.8.1...v1.8.2
[1.8.1]: https://github.com/nmajestic/subcore/compare/v1.8.0...v1.8.1
[1.8.0]: https://github.com/nmajestic/subcore/compare/v1.7.0...v1.8.0
[1.7.0]: https://github.com/nmajestic/subcore/compare/v1.5.0...v1.7.0
[1.6.0]: https://github.com/nmajestic/subcore/compare/v1.5.0...v1.7.0
[1.5.0]: https://github.com/nmajestic/subcore/compare/v1.0.0...v1.5.0
[1.3.0]: https://github.com/nmajestic/subcore/compare/v1.0.0...v1.5.0
[1.2.0]: https://github.com/nmajestic/subcore/compare/v1.0.0...v1.5.0
[1.1.0]: https://github.com/nmajestic/subcore/compare/v1.0.0...v1.5.0
[1.0.0]: https://github.com/nmajestic/subcore/releases/tag/v1.0.0
