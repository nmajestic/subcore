# Installing Subcore

Subcore supports **Linux x86_64** and RimWorld 1.7 (Waylith).

## Quick Install

Install the latest release (`subcore`, `subcore-mcp`, and the bundled `Subcore.Link` mod) and register supported AI hosts:

```bash
curl -fsSL https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.sh | bash
```

This installs binaries and `link/` to `~/.local/share/subcore`, creates symlinks in `~/.local/bin`, and runs `subcore install`. Ensure `~/.local/bin` is on your `PATH`.

### Local Tarball & Checksum Install

For offline or pinned installs, download `subcore-linux-x64.tar.gz` and its SHA-256 checksum from GitHub Releases, then run:

```bash
bash scripts/install.sh --from-tarball /path/to/subcore-linux-x64.tar.gz --checksum <sha256>
```

Pass `--skip-host-install` if you only want to install the binaries and configure hosts later with `subcore install`.

### Updating & Diagnostics

```bash
# Update Subcore to the latest release
subcore update

# Verify RimWorld install, Vulkan/graphics, .NET, and host registrations
subcore doctor
```

---

## Supported Linux Hosts

Run `subcore install` after installing or adding a new host, then **restart the host** (or run `/reload-plugins` in Claude Code) so it picks up the updated MCP server and plugin files.

### Claude Code

- **Plugin path:** `~/.claude/skills/subcore/` (auto-loaded as `subcore@skills-dir`).
- **Integration:** Registers the `subcore` MCP server via `.mcp.json` inside the plugin directory, ships all Subcore skills and `/subcore:test`, and supports specialist subagents. Never edits `~/.claude/settings.json`.
- **Verify:** `claude plugin validate --strict ~/.claude/skills/subcore`

### Claude Desktop

- **Linux install methods:** Official `.deb` (Ubuntu/Debian), AUR `claude-desktop` (Arch), or AppImage.
- **Code tab (recommended):** Full modding mode. Reuses the native plugin at `~/.claude/skills/subcore/`, including skills, `/subcore:test`, subagents, file editing, and MCP tools.
- **Chat tab (inspect/launch-only):** Reads `$XDG_CONFIG_HOME/Claude/claude_desktop_config.json` (default `~/.config/Claude/claude_desktop_config.json`). `subcore install` backs up the file before adding `mcpServers.subcore`. Because the Chat tab has no built-in local file editor, it is limited to inspecting, building, and launching via MCP tools and MCP Prompts (`test`) unless you also configure a filesystem MCP server.
- **Cowork:** Unsupported. Runs inside a QEMU/KVM VM boundary without access to your host RimWorld install, Steam library, or GPU.

### Antigravity App

- **Linux install methods:** Official Linux `.tar.gz` tarball or AUR.
- **Plugin path:** `~/.gemini/config/plugins/subcore/` (shared with Antigravity CLI).
- **Integration:** Registers `mcp_config.json` (with an absolute path to `subcore-mcp`), `rules/AGENTS.md`, skills, `/test`, and specialist subagents.

### Antigravity CLI (`agy`)

- **Plugin path:** Shares `~/.gemini/config/plugins/subcore/` with Antigravity App—installing once enables both surfaces.
- **Verify:** `agy plugin validate --strict ~/.gemini/config/plugins/subcore`

> **Note:** GUI hosts launched from a desktop entry often inherit a minimal `PATH` without `~/.local/bin`. `subcore install` always writes an absolute path for `subcore-mcp` in host configs. You can override host paths or `mcp_command` in `~/.config/subcore/config.json`.

---

## RimWorld 1.7 (Waylith) Graphics Requirements

- **Headless runs (`-Headless`):** Require **no Vulkan driver** and no GPU. Useful for fast XML validation, C# startup checks, and headless scenario runs.
- **Visual capture & GUI runs (`-NoWindow` or windowed):** Require either a native Vulkan GPU driver (`libvulkan.so.1`) or Mesa's software Vulkan driver (`lavapipe`, e.g., `vulkan-swrast` on Arch or `mesa-vulkan-drivers` on Debian/Ubuntu).

`subcore doctor` checks for `libvulkan.so.1` and reports whether graphics-mode launches are available.
