# ENG-999: Safety, Permissions, and IP Audit

Linear: [ENG-999](https://linear.app/nmajestic/issue/ENG-999/review-safety-and-ip-before-going-public) · Subtask: `ENG-999A`

This audit verifies Subcore's repository history, codebase, MCP tool surface, and runtime isolation against every IP, EULA, and safety requirement in `ENG-999` prior to public `v1.0.0` release. All findings below are backed by direct repository inspection and git-history scans; remediations for identified gaps are scoped for `ENG-999B`.

## 1. IP & Git History Scan

### 1.1 Full Git History Binary, Asset & Log Scan

- **Commits scanned:** `541` commits across all refs (`git log --all --oneline | wc -l`), covering `365` unique file paths.
- **File extensions across entire git history:** `cs` (265), `md` (49), `xml` (18), `csproj` (14), `props` (4), `yml` (3), `gitignore` (3), `txt` (2), `slnx` (2), `yaml` (1), `sh` (1), `py` (1), `json` (1), `editorconfig` (1).
- **RimWorld DLLs, game logs, and Ludeon assets:**
  - `git log --all --name-only --pretty=format:"" | grep -E '\.(png|jpg|jpeg|gif|webp|bmp|ico|svg|dds|wav|ogg|mp3|dll|exe|pdb|so|dylib|log)$'` returned **0 files**.
  - `git log --all --pretty=format:"%H %s" --name-only | rg -i "(Assembly-CSharp|UnityEngine|Waylith|0Harmony|Player\.log|\.dll$|\.dds$|\.wav$|\.ogg$|\.exe$|\.pdb$)"` matched only `src/Subcore.Core/Hosts/Content/skills/rendering/references/waylith-rendering.md` (a documentation reference file) and three commit messages (`75b7f82b`, `bf867a31`, `83a02a8b`) describing tooling fixes.
  - The only `.txt` files in history are synthetic test fixtures: `tests/Subcore.Tests/Samples/broken-run.txt` and `tests/Subcore.Tests/Samples/player-log.txt`.
- **Verdict:** **PASS** — Zero RimWorld DLLs, `Player.log` files, decompiled `.cs` dumps, or Ludeon `.dds`/`.wav`/`.ogg`/texture assets exist anywhere in git history.

### 1.2 Host Content (`Skills`, `References`, `Rules`) & `fixtures/`

- Inspected all 13 files under `src/Subcore.Core/Hosts/Content/` (`469` lines total across `rules/AGENTS.md`, `skills/*/body.md`, `skills/*/references/*.md`, and `skills/test/SKILL.md`) and all files under `fixtures/`.
- `src/Subcore.Core/Hosts/Content/` contains original Subcore authoring guides and explicitly instructs agents never to read or grep whole decompiled RimWorld `.cs` files (`rules/AGENTS.md:17`, `skills/source/body.md:3,12`).
- `fixtures/` contains small original test mods (`CSharp`, `Harmony`, `MultiProject`, `Storyteller`, `XmlOnly`) with no copied Ludeon code or vanilla XML dumps.
- **Verdict:** **PASS**

### 1.3 Ludeon EULA Compliance & Mandatory Non-Endorsement Disclaimer

- **Local Decompilation Policy:** Documented in `docs/findings/v0.1.0.md:14-16,36` and `docs/research/eng-925-assemblies-and-decompiling.md:97-115`. Subcore decompiles only on the user's machine from the user's own install into a local cache outside the repo, and never redistributes decompiled source or game DLLs.
- **Mod Scaffold Templates (`src/Subcore.Core/Scaffold/ModScaffoldGenerator.cs`):**
  - `LudeonEulaDisclaimer` is defined at `ModScaffoldGenerator.cs:15-16` and included in generated `README.md` (`ModScaffoldGenerator.cs:238`).
  - `ModAdoptService.cs:622-624` includes a `## Disclaimer` section in adopted `README.md` files.
  - Note: Generated `docs/index.md` (`ModScaffoldGenerator.cs:241-253`) and `docs/guides/getting-started.md` (`ModScaffoldGenerator.cs:261-275`) do not repeat the disclaimer.
- **Subcore Public Docs (`README.md`):**
  - **GAP:** `README.md` (438 lines) contains **no** Ludeon non-endorsement disclaimer (required by Ludeon EULA lines 30–34 covering tools/plugins).
- **Verdict:** **GAP** (`README.md` missing mandatory Ludeon non-endorsement disclaimer).

---

## 2. Safety & Permissions Audit

### 2.1 Subcore Link Unix Socket & Inert-by-Default Behaviour

- **Socket Path Allocation (`src/Subcore.Core/Link/LinkSocketPaths.cs`):**
  - `CreateSocketPath` (`LinkSocketPaths.cs:22-48`) places sockets under `$XDG_RUNTIME_DIR/subcore/link-<8hex>.sock`, falling back to `/tmp/subcore-<uid>/link-<8hex>.sock` (via `geteuid()` on Linux) when the UTF-8 byte length exceeds `MaxUnixSocketPathBytes` (`100` bytes, safely under Linux's 108-byte `sun_path` limit).
  - Sets directory permissions to `0700` (`UserRead | UserWrite | UserExecute`) via `File.SetUnixFileMode` (`LinkSocketPaths.cs:40-45`).
- **Socket Server Permissions (`src/Subcore.Link/LinkProtocol.cs`):**
  - `LinkSocketTransport.Start()` (`LinkProtocol.cs:313-340`) re-enforces `0700` on the parent directory (`LinkProtocol.cs:323-328`), removes any stale socket file (`LinkProtocol.cs:331-332`), binds the Unix domain socket (`LinkProtocol.cs:334-335`), and sets socket file permissions to `0600` (`UserRead | UserWrite`, `LinkProtocol.cs:337-338`).
- **Inert When `SUBCORE_LINK_SOCKET` Is Unset:**
  - `LinkModEntry` (`src/Subcore.Link/LinkModEntry.cs:11-13`) returns immediately if `SUBCORE_LINK_SOCKET` is null or whitespace, creating no `GameObject` and starting no socket thread.
  - `Startup` (`src/Subcore.Link/Startup.cs:12-15`) returns immediately if both `SUBCORE_LINK` (`LinkMarkers.EnvironmentVariable`) and `SUBCORE_LINK_SOCKET` are unset.
- **Verdict:** **PASS**

### 2.2 MCP Tool Annotations & Permission Documentation

Inspected all 8 tools in `src/Subcore.Mcp/Tools/`:

| Tool | File:Line | `ReadOnly` | `Destructive` | `Idempotent` | `OpenWorld` | Assessment |
|---|---|---|---|---|---|---|
| `subcore_status` | `src/Subcore.Mcp/Tools/StatusTool.cs:13` | `true` | `false` | `true` | `false` | **PASS** |
| `subcore_src` | `src/Subcore.Mcp/Tools/SrcTool.cs:18` | `true` | `false` | `true` | `false` | **PASS** |
| `subcore_log` | `src/Subcore.Mcp/Tools/LogTool.cs:13` | `true` | `false` | `true` | `false` | **PASS** |
| `subcore_harmony` | `src/Subcore.Mcp/Tools/HarmonyTool.cs:28` | `true` | `false` | `true` | `false` | **PASS** |
| `subcore_def` | `src/Subcore.Mcp/Tools/DefTool.cs:28` | `true` | `false` | `true` | `false` | **PASS** |
| `subcore_verify` | `src/Subcore.Mcp/Tools/VerifyTool.cs:23` | `true` | `false` | `true` | `false` | **PASS** |
| `subcore_config` | `src/Subcore.Mcp/Tools/ConfigTool.cs:12` | `false` | `false` | `true` | `false` | **PASS** |
| `subcore_dev` | `src/Subcore.Mcp/Tools/DevTool.cs:18` | `false` | `false` | `false` | `false` | **GAP** |

- **GAP 1 (`DevTool.cs:18`):** `subcore_dev` is annotated `Destructive = false`, even though it can run `format` (rewrites source files in place), `deploy` with `takeover=true` (replaces/deletes non-Subcore folders in `Mods/`), and `stop` (terminates running RimWorld processes). `Destructive` should be `true`.
- **GAP 2 (`README.md`):** `README.md` does not clearly document what the MCP agent can do autonomously (including `dotnet build`/MSBuild execution, file formatting, deployment, and game launch) or how users can restrict permissions in their AI host using MCP tool annotations.
- **Verdict:** **GAP**

### 2.3 Untrusted-Mod Safety

1. **`Projects` Root Boundary Enforcement:**
   - `DevTool.OpenMod` (`src/Subcore.Mcp/Tools/DevTool.cs:220-221`) resolves any arbitrary path `host.FullPath(mod, Environment.CurrentDirectory)` (or `"."`) without checking whether the target mod directory is inside the configured `ProjectsDir` (`PathResolver.ProjectsDir()` in `src/Subcore.Core/Configuration/PathResolver.cs:42-52`).
   - `ModTasks` (`src/Subcore.Core/Build/ModTasks.cs:76-93`) invokes `dotnet build`, `dotnet test`, and `dotnet format` on `mod.BuildTargets()` without boundary validation; building an untrusted mod repo executes arbitrary MSBuild targets.
   - `ModAdoptService.Adopt` (`src/Subcore.Core/Scaffold/ModAdoptService.cs:97-108`) operates on any `request.RepoRoot` without checking `ProjectsDir`.
   - **Verdict:** **GAP** — Autonomous `build` / `deploy` / `adopt` does not enforce configured `ProjectsDir` root boundaries.
2. **Untrusted Third-Party Mod XML & `Player.log` Framing (Indirect Prompt Injection):**
   - `DefTool.cs` (`src/Subcore.Mcp/Tools/DefTool.cs:70-130`) returns third-party mod XML and def strings (`subcore_def` `find`, `show`, etc.) directly in JSON responses with no untrusted-data framing or prompt-injection warning.
   - `LogTool.cs` (`src/Subcore.Mcp/Tools/LogTool.cs:27-43`) returns `Player.log` entries directly in JSON responses. `LogScrubber.Scrub` (`src/Subcore.Core/Logs/LogScrubber.cs:16-22`) scrubs home directories, machine names, `Command:`/`Machine Name:` lines, and Steam IDs, but does not frame untrusted third-party log text against indirect prompt injection.
   - **Verdict:** **GAP** — Missing explicit untrusted-data framing on third-party mod XML and `Player.log` outputs returned via MCP.

### 2.4 Backups & Restoration

- **Host Configs (`src/Subcore.Core/Hosts/HostInstaller.cs`, `HostUninstaller.cs`):**
  - `HostInstaller.InstallClaudeDesktop` (`HostInstaller.cs:165-173`) creates a timestamped backup via `NextBackupPath(configPath)` (`<path>.bak.<yyyyMMdd-HHmmss>`, `HostInstaller.cs:250-261`) before writing `claude_desktop_config.json` atomically (`WriteAtomic`, `HostInstaller.cs:263-281`).
  - `HostUninstaller.RemoveClaudeDesktopEntry` (`HostUninstaller.cs:91-95`) likewise creates a timestamped backup before removing `mcpServers.subcore`.
  - Antigravity and Claude Code plugins are written only inside Subcore-owned plugin folders (`~/.gemini/config/plugins/subcore/`, `~/.claude/skills/subcore/`).
- **`ModsConfig.xml` & `Prefs.xml` (`src/Subcore.Core/Launch/TestProfile.cs`):**
  - `TestProfile.Write` (`TestProfile.cs:83-99`) writes `ModsConfig.xml` and `Prefs.xml` exclusively inside Subcore's isolated `XDG_CONFIG_HOME` profile directory (`TestProfile.DataFolder`, `TestProfile.cs:35`). The player's own `~/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/` is never modified.
- **Verdict:** **PASS**

### 2.5 Deploy Deletion Guard (`src/Subcore.Core/Mods/ModInstaller.cs`)

- `ModInstaller.Copy` (`ModInstaller.cs:138-139`) writes `.subcore-deploy.json` (`MarkerName`, `ModInstaller.cs:13`) in every deployed mod folder.
- `ModInstaller.RequireReplaceable` (`ModInstaller.cs:165-185`):
  - Even when `takeover=true`, refuses to delete a non-symlink folder containing `mod.Root` or `.git` (`ModInstaller.cs:169-171`), protecting source repos from deletion.
  - When `takeover=false`, requires `.subcore-deploy.json` to exist and match `mod.PackageId` (`ModInstaller.cs:176-182`).
- `LinkMod.Install` (`src/Subcore.Core/Mods/LinkMod.cs:16-24`) calls `ModInstaller.Update` with `takeover: false` (`ModInstaller.cs:48`).
- **Note:** `DevTool.cs:27` exposes `takeover` to MCP callers (`subcore_dev(action="deploy", takeover=true)`), allowing an autonomous agent to override the marker guard for non-`.git` folders in `Mods/` if `takeover=true` is passed.
- **Verdict:** **PASS** (with note to document/restrict `takeover` if desired).

---

## 3. Summary Checklist

| Area | Check | Status | Evidence (`file:line`) |
|---|---|---|---|
| **IP** | Git history free of RimWorld DLLs, logs, decompiled dumps, Ludeon assets | **PASS** | `541` commits / `365` paths scanned; `0` `.dll`/`.log`/`.dds`/`.wav`/`.ogg` files |
| **IP** | `Hosts/Content/` skills/rules/refs & `fixtures/` free of Ludeon code/XML dumps | **PASS** | `src/Subcore.Core/Hosts/Content/` (13 files, 469 lines), `fixtures/` |
| **IP** | Local-only decompile policy & `ModScaffoldGenerator` EULA disclaimer | **PASS** | `docs/findings/v0.1.0.md:14-16`, `ModScaffoldGenerator.cs:15-16,238`, `ModAdoptService.cs:622-624` |
| **IP** | Ludeon non-endorsement disclaimer in Subcore `README.md` | **GAP** | `README.md` (missing EULA lines 30–34 disclaimer) |
| **Safety** | Link socket `0700` dir / `0600` socket under `$XDG_RUNTIME_DIR` (or `/tmp/subcore-<uid>`) | **PASS** | `LinkSocketPaths.cs:22-48`, `LinkProtocol.cs:313-340` |
| **Safety** | `Subcore.Link` inert when `SUBCORE_LINK_SOCKET` is unset | **PASS** | `LinkModEntry.cs:11-13`, `Startup.cs:12-15` |
| **Safety** | MCP tool annotations accurate (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`) | **GAP** | `DevTool.cs:18` sets `Destructive = false` despite `format`/`deploy --takeover`/`stop` |
| **Safety** | Public docs explain what the MCP agent can do and how to restrict it | **GAP** | `README.md` lacks agent capability & permission-restriction section |
| **Safety** | Autonomous `build` / `deploy` / `adopt` restricted to configured `ProjectsDir` | **GAP** | `DevTool.cs:220-221`, `ModTasks.cs:76-93`, `ModAdoptService.cs:97-108` lack `ProjectsDir` check |
| **Safety** | Untrusted third-party mod XML & `Player.log` framed against indirect prompt injection | **GAP** | `DefTool.cs:70-130`, `LogTool.cs:27-43` return raw content without untrusted-data framing |
| **Safety** | External files (`claude_desktop_config.json`) backed up before edit; `ModsConfig.xml` isolated | **PASS** | `HostInstaller.cs:165-173,250-261`, `HostUninstaller.cs:91-95`, `TestProfile.cs:35,83-99` |
| **Safety** | Deploy never deletes folders it did not create (`.subcore-deploy.json` + `.git` guard) | **PASS** | `ModInstaller.cs:13,138-139,165-185` |

---

## 4. Remediations Required Before v1.0.0 (`ENG-999B`)

1. **Add Ludeon EULA Non-Endorsement Disclaimer to `README.md`:** Add the mandatory Ludeon Studios non-endorsement/non-affiliation disclaimer (EULA lines 30–34 covering tools/plugins) to `README.md` (and optionally `ModScaffoldGenerator.cs` generated `docs/index.md`).
2. **Document Agent Capabilities & Host Permission Controls in `README.md`:** Clearly document what `subcore-mcp` tools can execute autonomously (MSBuild via `build`/`test`, formatting, deployment, game launch) and how users can restrict them via host tool-approval / read-only settings.
3. **Fix `subcore_dev` `Destructive` Annotation:** Update `src/Subcore.Mcp/Tools/DevTool.cs:18` from `Destructive = false` to `Destructive = true` (since `format`, `deploy(takeover=true)`, and `stop` mutate/delete/terminate).
4. **Enforce `ProjectsDir` Boundary on Autonomous Mod Operations:** Validate in `DevTool.OpenMod` (and/or `ModTasks` / `ModAdoptService`) that target mod paths reside inside the configured `ProjectsDir` (with an explicit opt-out or config override only when intended) before running `dotnet build`/`test`/`format`, `deploy`, or `adopt`.
5. **Add Untrusted-Data Framing in `DefTool` and `LogTool`:** Wrap or annotate third-party mod XML (`subcore_def`) and `Player.log` text (`subcore_log`) with explicit untrusted-data framing (e.g., an `untrusted_data` envelope / warning field) to mitigate indirect prompt injection.
