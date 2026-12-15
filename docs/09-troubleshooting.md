---
description: "Quick fixes for common Subcore setup, AI assistant, Linux Vulkan, deploy, hot reload, launch, and index issues."
---

# Troubleshooting

Most Subcore hiccups come down to a missing `PATH` entry, a non-standard RimWorld folder, or an AI host that hasn't reloaded its config yet. Here are the fastest ways to get unstuck.

## Start here: `subcore doctor`

When something feels off, run this first:

```bash
subcore doctor
```

It checks your detected AI hosts, RimWorld and mod folders, `.NET 10` SDK, `git`, Vulkan, and the bundled `Subcore.Link` mod in one pass. Every line shows `ok`, `warn`, `fail`, or `not_found`—and when something needs attention, it prints the exact fix right next to it.

## `subcore` command not found after installing

The installer places the binaries in a per-user bin folder, which your current terminal may not be reading yet.

- **Linux:** `install.sh` symlinks `subcore` and `subcore-mcp` into `~/.local/bin`. Add it to your shell profile (`~/.bashrc`, `~/.zshrc`, or equivalent), then open a new shell:

  ```bash
  export PATH="$HOME/.local/bin:$PATH"
  ```

- **Windows:** `install.ps1` installs into `%LOCALAPPDATA%\subcore\bin` and adds that folder to your User `PATH`. Close and reopen your terminal (or restart your editor) so the updated `PATH` takes effect.

If you want to double-check the full install steps, see [Getting started](01-getting-started.md).

## Subcore can't find my RimWorld 1.7 install

Subcore auto-detects standard Steam libraries. If your RimWorld 1.7 install lives in a custom Steam library or a DRM-free folder, point Subcore at it directly in `config.json`:

- **Linux:** `~/.config/subcore/config.json`
- **Windows:** `%APPDATA%\subcore\config.json`

```json
{
  "game_dir": "/path/to/RimWorld"
}
```

You can also override it for a single shell or command with `SUBCORE_GAME_DIR` or `--game-dir <folder>`. Run `subcore config` afterward to confirm every folder Subcore resolved and where each value came from. See [Configuration and safety](07-configuration-and-safety.md) for all config keys and precedence rules.

## My AI assistant doesn't see Subcore tools

First, register (or refresh) your hosts and reload the assistant:

```bash
subcore install
```

Then restart your AI app so it picks up the new MCP entry. In **Claude Code**, you can run `/reload-plugins` instead of restarting; in **T3 Code**, start a new thread after reloading.

If tools are still missing or behaving oddly, check these host-specific gotchas:

- **Claude Desktop:** Switch to the **Code** tab for full modding. The **Chat** tab can inspect and launch through Subcore's MCP tools, but it can't edit your local mod files on its own. **Cowork** runs inside a VM without access to your RimWorld install or GPU and isn't supported.
- **T3 Code + Claude Code installed together:** Subcore intentionally lets T3 Code own `mcpServers.subcore` in `userdata/settings.json` and omits `~/.claude/skills/subcore/.mcp.json` so `claudeAgent` doesn't load every Subcore tool twice. Run `subcore doctor` if you see duplicate tools or blocked calls—it will tell you if an old manual `subcore` entry is still sitting in `~/.claude.json` (or `~/.claude/skills/subcore/.mcp.json`), or if `"subcore"` is listed under `disabledAgentMcpServers` in T3 Code's `settings.json`.
- **GUI apps missing `~/.local/bin` on `PATH`:** Desktop apps often launch without your shell's `PATH` customizations. `subcore install` writes the absolute path to `subcore-mcp` to avoid this, so if you moved the binary later, set `mcp_command` in `config.json` to the new absolute path and run `subcore install` again.

For per-host setup details, see [Working with AI assistants](03-working-with-ai-assistants.md).

## Screenshots or visible launches fail on Linux (Vulkan / headless)

Offline commands (`subcore index`, `subcore def`, `subcore src`, `subcore lint`, `subcore build`) don't need a GPU at all. Launching RimWorld 1.7, however, requires a working Vulkan driver—even when no window is shown.

Subcore gives you three launch window modes:

| Mode | Flag | What it does |
| --- | --- | --- |
| **Hidden** (default) | `--window hidden` | Starts RimWorld with `-NoWindow` so nothing steals focus. Needs Vulkan; `subcore capture def` works here, and screen/map captures use offscreen fallback. |
| **Virtual** (Linux) | `--window virtual` | Wraps the game in `xvfb-run` (requires both `xvfb-run` and `Xvfb` on `PATH`) for full-frame screenshots without opening a window on your desktop. |
| **Visible** | `--window visible` | Opens a normal game window on your display for live visual inspection and full-frame `capture screen` / `capture map`. |

If `subcore doctor` reports a missing Vulkan loader (`libvulkan.so.1`) or no Vulkan ICD manifests—or if you're on a VM or headless machine without a hardware Vulkan GPU—install Mesa's software Vulkan driver:

- **Arch Linux:** `sudo pacman -S vulkan-icd-loader vulkan-swrast`
- **Debian / Ubuntu:** `sudo apt install mesa-vulkan-drivers`

For `--window virtual`, also make sure Xvfb is installed (`xorg-server-xvfb` on Arch, `xvfb` on Debian/Ubuntu). See [Live testing and debugging](05-live-testing-and-debugging.md) for capture examples.

## `subcore deploy` refuses to overwrite a mod folder

That's a safety guard, not a bug. Whenever Subcore deploys a mod, it writes a `.subcore-deploy.json` marker inside the deployed folder. If a folder is already sitting in RimWorld's `Mods` directory without that marker (or was deployed from a different mod), Subcore stops so it won't wipe out your manual work.

If you want Subcore to replace an older manually installed copy, pass `--takeover` once:

```bash
subcore deploy --takeover
```

After that, the folder has a `.subcore-deploy.json` marker and future deploys update it automatically.

One hard boundary: Subcore will never overwrite a folder that contains `.git` or your mod's own source repository, even with `--takeover`. Move the repo out of RimWorld's `Mods` folder and deploy from your projects folder instead. See [Configuration and safety](07-configuration-and-safety.md).

## Hot reload says a restart is required

Live hot reload works when your changes fit cleanly into the running game:

- **Reloads live:** editing XML defs, swapping textures, or changing code inside an existing C# method body.
- **Requires a restart:** adding new C# types, adding or changing fields or method signatures, changing Harmony patch targets, or targeting a game instance that loaded an older build of the mod DLL.

When you run `subcore deploy --hot`, you usually don't have to do anything—Subcore automatically falls back to a clean build, deploy, and restart whenever a change can't be hot-reloaded. It only stops and reports `restart_required` if you explicitly pass `--no-restart`. See [Live testing and debugging](05-live-testing-and-debugging.md) for the full hot-reload workflow.

## A test game hangs or stays open in the background

Test games intentionally stay open after `subcore launch` finishes so you (or your AI assistant) can inspect state, take captures, and hot-reload changes.

- **Close any running test game:**

  ```bash
  subcore stop
  ```

  If the game doesn't exit cleanly on its own, `subcore stop` forces it closed.

- **See why startup stalled or errored:**

  ```bash
  subcore log
  ```

  To inspect the complete stack trace for a specific error number shown in the summary, run `subcore log --full <number>`.

- **Give slower machines or large modlists more time:** The default launch timeout is `180` seconds. Raise it with `--timeout`:

  ```bash
  subcore launch --timeout 300
  ```

Check the [Command cheat sheet](08-command-cheat-sheet.md) for all `launch`, `stop`, and `log` flags.

## Stale index or odd lookup results after a RimWorld update

Subcore caches the IL symbol graph and vanilla/DLC def snapshot per RimWorld build. After a RimWorld update—or if `subcore src` / `subcore def` returns unexpected results—check what's currently cached:

```bash
subcore index --status
```

To rebuild the current RimWorld build's index from scratch:

```bash
subcore index --force
```

(Add `--mods` if you also want to refresh indexed 1.7 mod assemblies.)

If older RimWorld builds are taking up disk space, clean them up while keeping your current build:

```bash
subcore index --prune
```

You can also pass `--keep <n>` to retain more than one build, or `--build <build-key>` to remove a specific build.

## Still stuck? Reporting a bug

If `subcore doctor` and the fixes above don't clear it up, open an issue on [GitHub](https://github.com/nmajestic/subcore/issues) and include:

1. Your **OS** (Linux distro or Windows version)
2. Your **AI assistant** (or note if you're using the CLI directly)
3. The output of `subcore doctor`
4. The exact error message (and `subcore log` output if it happened during a test launch)
