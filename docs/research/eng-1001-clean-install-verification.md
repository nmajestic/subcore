# ENG-997C & ENG-1001: Self-Contained `linux-x64` Release & Clean-Environment Install Verification

**Date:** 2026-12-14
**Branch:** `t3/verify-linux-clean-install`
**Scope:** Clean isolated-environment Linux verification runs on this host (`linux-x64`, .NET SDK `10.0.114` present in `/usr/bin/dotnet`), simulating fresh Arch Linux (AUR/tarball host layout) and Ubuntu/Debian (`.deb` Claude Desktop + Antigravity host layout) sandboxes.

---

## 1. Self-Contained `linux-x64` Release Publish & Packaging

Published matching `.github/workflows/release.yml`:

```bash
dotnet publish src/Subcore.Cli/Subcore.Cli.csproj \
  -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -o "$STAGE_DIR"

dotnet publish src/Subcore.Mcp/Subcore.Mcp.csproj \
  -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -o "$STAGE_DIR"

tar -czf "$OUT_DIR/subcore-linux-x64.tar.gz" -C "$STAGE_DIR" subcore subcore-mcp link
sha256sum subcore-linux-x64.tar.gz > SHA256SUMS.txt
```

### Exact Artifact Sizes & Checksum

| Artifact | Exact Size (bytes) | Human Size | Notes |
| --- | ---: | ---: | --- |
| `subcore` | `99822660` | ~95.2 MiB | Self-contained single-file CLI (`linux-x64`) |
| `subcore-mcp` | `102641283` | ~97.9 MiB | Self-contained single-file MCP server (`linux-x64`) |
| `link/1.7/Assemblies/Subcore.Link.dll` | `237056` | ~231.5 KiB | Bundled alongside `link/About/About.xml` and `link/LoadFolders.xml` |
| `subcore-linux-x64.tar.gz` | `83717135` | ~79.8 MiB | Compressed release archive |

- **SHA-256 (`subcore-linux-x64.tar.gz`):** `19bb7ece60e05ddc6ab54209f1b595cf7b3cca88130a2c1c84597bfa45c69d6e`
- **Publish warning observed:**
  - `src/Subcore.Core/Patching/HarmonyPatchReader.cs(525,31): warning IL3000: 'System.Reflection.Assembly.Location.get' always returns an empty string for assemblies embedded in a single-file app. If the path to the app directory is needed, consider calling 'System.AppContext.BaseDirectory'.`

---

## 2. Clean Sandbox 1 — Simulated Fresh Arch Linux Machine

**Environment:** Isolated `HOME`, `XDG_CONFIG_HOME`, `XDG_CACHE_HOME`, `XDG_DATA_HOME`, `XDG_RUNTIME_DIR` (`0700`), `PATH="$HOME/.local/bin:/usr/bin:/bin"`, pre-created `~/.claude/`, `~/.config/Claude/claude_desktop_config.json` (with `preferences`), `~/.gemini/antigravity/`, and `~/Projects`.

### Results

| Step | Command / Check | Verdict | Observed Output / Details |
| --- | --- | --- | --- |
| 1. Tarball install | `bash scripts/install.sh --from-tarball ... --checksum ...` | **PASS** | Installed to `~/.local/share/subcore`, symlinked `~/.local/bin/subcore` & `subcore-mcp`. Registered `claude-code`, `claude-desktop` (created backup `claude_desktop_config.json.bak.20261214-145804`), `antigravity-app`; skipped `antigravity-cli`. |
| 2. Binary symlinks | `subcore --version` & `readlink -f ~/.local/bin/subcore-mcp` | **PASS** | `0.8.0-dev`; symlink resolved to `~/.local/share/subcore/subcore-mcp`. |
| 3. Host install | `subcore install` | **PASS** | Idempotent: `claude-code`, `claude-desktop`, `antigravity-app` all reported `already up to date`. |
| 4. Doctor diagnostics | `subcore doctor --json` | **PARTIAL (expected)** | `link`: `ok` (`v0.8.0-dev` at `~/.local/share/subcore/link`). `claude-code`, `claude-desktop`, `antigravity-app`: `ok`, `registered: true`, `up_to_date: true`, `mcp_ok: true` (`MCP server started (8 tools)`). `antigravity-cli`: `not_found`. `prerequisites`: `dotnet-sdk` (`10.0.114`), `git` (`2.56.1`), `glslangValidator` (`11:16.6.0`), `vulkan` (`libvulkan.so.1 (radeon_icd.json)`) all `ok`. `paths`: `game` and `mods` `fail` (no Steam/RimWorld install in sandbox `HOME`); `projects` `ok`; `log` `warn`. |
| 5. Plugin bundle counts | File counts in `~/.claude/skills/subcore` & `~/.gemini/config/plugins/subcore` | **PASS** | Both hosts received **24 skills** and **7 subagents**. |
| 6. Self-update | `subcore update --from-tarball ... --checksum ... --skip-host-refresh --json` | **PASS (with gap)** | Returned `"ok":true, "updated":true, "current_version":"0.8.0-dev", "new_version":"local", "hosts_refreshed":false`. **Install path mismatch found** (see Section 4). |
| 7. First-mod tutorial | `subcore new "Trail Rations" --template xml --author Tester --dir "$HOME/Projects"` + custom `ThingDef` XML + `subcore lint` + `subcore docs --check` | **PASS** | Created 11 files + git repo at `~/Projects/TrailRations`. `subcore lint`: `Lint PASSED: tester.trailrations (0 errors, 0 warnings)`. `subcore docs --check`: `[OK] tester.trailrations (slug: trail-rations) — 2 page(s) checked, 0 updated`. |

---

## 3. Clean Sandbox 2 — Simulated Fresh Ubuntu/Debian Machine

**Environment:** Isolated `HOME` and `XDG_*` with Debian/Ubuntu Claude Desktop `.deb` config layout (`~/.config/Claude/claude_desktop_config.json` pre-seeded with an existing `filesystem` MCP server and `globalShortcut`) and Antigravity standard layout (`~/.gemini/antigravity/`), without pre-creating `~/.claude/`.

### Results

| Step | Command / Check | Verdict | Observed Output / Details |
| --- | --- | --- | --- |
| 1. Tarball install | `bash scripts/install.sh --from-tarball ... --checksum ...` | **PASS** | `claude-code` skipped (not found initially); `claude-desktop` installed and created backup `claude_desktop_config.json.bak.20261214-145834` while also writing `~/.claude/skills/subcore` for the Code tab; `antigravity-app` installed. |
| 2. Config merge & backup | Inspect `claude_desktop_config.json` | **PASS** | Preserved existing `mcpServers.filesystem` and `globalShortcut` while adding `mcpServers.subcore` pointing to `~/.local/share/subcore/subcore-mcp`. |
| 3. Idempotency | Second `subcore install` | **PASS** | `claude-code`, `claude-desktop`, `antigravity-app` all reported `already up to date`. Backup count remained 1 (no duplicate `.bak.*` file created). |
| 4. Doctor diagnostics | `subcore doctor --json` | **PARTIAL (expected)** | `claude-code`, `claude-desktop`, `antigravity-app` all `ok` with `MCP server started (8 tools)`; `link` `ok`; `game` & `mods` `fail` (expected without Steam/RimWorld in sandbox). |

---

## 4. Friction, Bugs, and Documentation Gaps Found

1. **Install directory mismatch between `scripts/install.sh` and `subcore update`:**
   - `scripts/install.sh` installs `subcore`, `subcore-mcp`, and `link/` into `~/.local/share/subcore` (by default `SUBCORE_INSTALL_DIR="$HOME/.local/share/subcore"`).
   - `subcore update --from-tarball ...` installs into `~/.local/lib/subcore` and repoints `~/.local/bin/subcore` and `~/.local/bin/subcore-mcp` to `~/.local/lib/subcore/*`.
   - Consequences observed in Sandbox 1:
     - `~/.local/share/subcore` (~193 MiB) is left orphaned on disk.
     - Existing host MCP configs (`.mcp.json`, `claude_desktop_config.json`, `mcp_config.json`) still point to `~/.local/share/subcore/subcore-mcp` (the old binary) when `--skip-host-refresh` is used, or until `subcore install` is re-run from the updated binary.
2. **CLI flag mismatch in `docs/first-mod.md`:**
   - `docs/first-mod.md` (Step 1, line 20) documents:
     `subcore new --template xml --name "My First Mod" --author "YourName"`
   - `subcore new --help` shows `<name>` is a positional argument, not `--name`:
     `subcore new <name> [options]`
   - Running the exact command from `docs/first-mod.md` would fail on `--name`.
3. **Single-file publish warning (`IL3000`):**
   - `src/Subcore.Core/Patching/HarmonyPatchReader.cs(525,31)` triggers `IL3000` (`Assembly.Location` returns `""` in single-file apps). Worth fixing or auditing if that code path runs inside `subcore` / `subcore-mcp`.
4. **Host `claude-desktop` vs `claude-code` detection ordering:**
   - In Sandbox 2 (`~/.claude/` initially absent), the first `subcore install` reported `claude-code skipped (not found)` and then `claude-desktop installed`, which created `~/.claude/skills/subcore/`. On the second `subcore install`, `claude-code` reported `already up to date`.

---

## 5. Remaining Scope for Full VM Verification

Because these checks ran in isolated `HOME`/`XDG_*` sandboxes on a single Linux host (with host `/usr/bin/dotnet` and `radeon_icd.json` Vulkan ICD present on the machine):
- **Fresh Arch & Ubuntu VMs without `.NET SDK` installed:** Verify `subcore` and `subcore-mcp` on a machine with zero system `dotnet` runtime/SDK packages installed, and verify `subcore doctor` behavior when `dotnet-sdk` is absent vs present.
- **Software Vulkan (`lavapipe`) rendering:** Verify `vulkan-swrast` (Arch) and `mesa-vulkan-drivers` (Ubuntu/Debian) with RimWorld 1.7 `-NoWindow` visual capture and `subcore deploy --launch` + `subcore link spawn`.
- **Native host packages:** Verify `claude` (`claude plugin validate --strict ~/.claude/skills/subcore`), `agy` (`agy plugin validate --strict ~/.gemini/config/plugins/subcore`), and real Claude Desktop `.deb` / AUR desktop entry launches.
