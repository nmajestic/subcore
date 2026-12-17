---
title: "Troubleshooting"
description: "Quick fixes for common Subcore setup, AI assistant, Linux Vulkan, deploy, hot reload, launch, and index issues."
sidebar:
  order: 9
  label: Troubleshooting
---

Most Subcore hiccups come down to a missing `PATH` entry, a RimWorld install in a custom folder, a missing Linux Vulkan driver, or an AI host that has not reloaded its config yet. This page gives you the fastest fix for each one.

## Start here: `subcore doctor`

Whenever something looks wrong, run `subcore doctor` first:

```bash
subcore doctor
```

It checks your detected AI hosts, enabled model-routing providers and sync status, RimWorld and mod folders, .NET 10 SDK, `git`, Vulkan, and the bundled `Subcore.Link` mod in one pass. Every line reports `ok`, `warn`, `fail`, or `not_found`, and prints the exact fix beside anything that needs attention.

## `subcore` command not found after installing

The installer places Subcore in a per-user bin directory that your current terminal session may not have loaded yet.

- **Linux:** `install.sh` symlinks `subcore` and `subcore-mcp` into `~/.local/bin`. Add it to your shell profile (`~/.bashrc`, `~/.zshrc`, or equivalent), then open a new shell:

  ```bash
  export PATH="$HOME/.local/bin:$PATH"
  ```

- **Windows:** `install.ps1` installs into `%LOCALAPPDATA%\subcore\bin` and adds that folder to your User `PATH`. Close and reopen your terminal (or restart your editor) so the updated `PATH` takes effect.

See [Getting started](01-getting-started.md) to review the full installation steps.

## Subcore cannot find my RimWorld 1.7 install

Subcore auto-detects standard Steam libraries. If RimWorld 1.7 lives in a custom Steam library or a DRM-free directory, point Subcore at it in `config.json`:

- **Linux:** `~/.config/subcore/config.json`
- **Windows:** `%APPDATA%\subcore\config.json`

```json
{
  "game_dir": "/path/to/RimWorld"
}
```

You can also override it for a single shell or invocation with `SUBCORE_GAME_DIR` or `--game-dir <folder>`. Run `subcore config` afterward to review or edit every resolved folder interactively, or `subcore config show` to print each path and where it came from. See [Configuration and safety](07-configuration-and-safety.md) for all keys and path precedence rules.

## My AI assistant does not see Subcore tools

First, register (or refresh) your detected hosts:

```bash
subcore install
```

Then restart your AI app so it loads the new MCP server entry. In **Claude Code**, you can run `/reload-plugins` instead of restarting; in **T3 Code**, start a new thread.

If tools are still missing or duplicated, check these host-specific details:

- **Claude Desktop:** Use the **Code** tab for full modding. The **Chat** tab can inspect and launch through Subcore's MCP tools, but it cannot edit your local mod files on its own. **Cowork** runs inside a VM away from your local RimWorld install and GPU and is not supported.
- **T3 Code + Claude Code installed together:** Subcore lets T3 Code own `mcpServers.subcore` in `userdata/settings.json` and omits `~/.claude/skills/subcore/.mcp.json` so `claudeAgent` does not load every Subcore tool twice. Run `subcore doctor` if you see duplicate tools or blocked calls; it flags stray manual `subcore` entries in `~/.claude.json` or `~/.claude/skills/subcore/.mcp.json`, or `"subcore"` listed under `disabledAgentMcpServers` in T3 Code's `settings.json`.
- **GUI apps missing `~/.local/bin` on `PATH`:** Desktop apps often launch without your shell's `PATH` customizations. `subcore install` writes the absolute path to `subcore-mcp` to prevent this, so if you move the binary later, set `mcp_command` in `config.json` to the new absolute path and re-run `subcore install`.
- **Upgrading from `v1.7.0` or older:** Older versions of `subcore update` could exit early right after replacing the binary, leaving AI hosts on older skills and rules. If that happens during an upgrade, run `subcore install` once to finish refreshing your AI hosts.

See [Working with AI assistants](03-working-with-ai-assistants.md) for full host setup details.

## Screenshots or visible launches fail on Linux (Vulkan and headless)

Offline commands (`subcore index`, `subcore def`, `subcore src`, `subcore lint`, `subcore build`) do not need a GPU at all. Launching RimWorld 1.7, however, initializes Waylith's Vulkan renderer and requires a working Vulkan driver, even when no window is shown.

Subcore provides three launch window modes:

| Mode | Flag | What it does |
| --- | --- | --- |
| **Hidden** (default) | `--window hidden` | Launches RimWorld with `-NoWindow` so nothing steals focus. Requires Vulkan; `subcore capture def` works here, and screen and map captures show the map without the interface. `capture window` needs one of the other two modes. |
| **Virtual** (Linux) | `--window virtual` | Wraps RimWorld in `xvfb-run` (requires `xvfb-run` and `Xvfb` on `PATH`) for full-frame screenshots without opening a desktop window. |
| **Visible** | `--window visible` | Opens a normal game window on your display for interactive testing and full-frame `capture screen` or `capture map`. |

If `subcore doctor` reports a missing Vulkan loader (`libvulkan.so.1`) or no Vulkan ICD manifests (or if you are on a VM or headless Linux box without a hardware Vulkan GPU), install Mesa's software Vulkan driver:

- **Arch Linux:** `sudo pacman -S vulkan-icd-loader vulkan-swrast`
- **Debian / Ubuntu:** `sudo apt install mesa-vulkan-drivers`

For `--window virtual`, also install Xvfb (`xorg-server-xvfb` on Arch, `xvfb` on Debian/Ubuntu). See [Live testing and debugging](05-live-testing-and-debugging.md) for capture examples.

## `subcore deploy` refuses to overwrite a mod folder

This is a safety guard, not an error. Whenever Subcore deploys a mod, it writes a `.subcore-deploy.json` ownership marker inside the deployed folder. If a folder already exists in RimWorld's `Mods/` directory without that marker (or belongs to a different mod), Subcore stops so it never wipes out your manual work.

To let Subcore replace an older manually installed copy, pass `--takeover` once:

```bash
subcore deploy --takeover
```

After that, the folder carries a `.subcore-deploy.json` marker and future deploys update it automatically.

> **Note:** One boundary never bends: Subcore will never overwrite a folder containing `.git` or your mod's source repository, even with `--takeover`. Move the repository out of RimWorld's `Mods/` folder and deploy from your projects folder instead. See [Configuration and safety](07-configuration-and-safety.md).

## Hot reload says a restart is required

Live hot reload applies edits that fit inside the running .NET 10 runtime:

- **Reloads live:** editing XML defs, swapping `.png` textures, or changing code inside an existing C# method body.
- **Requires a restart:** adding new C# types, adding or changing fields or method signatures, altering Harmony patch targets, or targeting a game instance running an older build of your mod DLL.

When you run `subcore deploy --hot`, you normally do not need to intervene: Subcore automatically falls back to a clean build, deploy, and restart whenever a change cannot be hot-reloaded. It only stops and reports `restart_required` if you explicitly pass `--no-restart`. See [Live testing and debugging](05-live-testing-and-debugging.md#hot-reload-edit-xml-textures-and-c-without-restarting).

## A test game hangs or stays open in the background

Test games stay open intentionally after `subcore launch` finishes so you (or your AI assistant) can inspect live state, grab screenshots, and hot-reload edits.

- **Close any running test game:**

  ```bash
  subcore stop
  ```

  If the game does not exit cleanly on its own, `subcore stop` forces it closed.

- **Check why startup stalled or errored:**

  ```bash
  subcore log
  ```

  Expand any numbered entry with its full stack trace using `subcore log --full <number>`.

- **Give slower machines or large mod lists more time:** The default launch timeout is `180` seconds. Increase it with `--timeout`:

  ```bash
  subcore launch --timeout 300
  ```

See the [Command cheat sheet](08-command-cheat-sheet.md) for all `launch`, `stop`, and `log` flags.

## Stale index or odd lookup results after a RimWorld update

Subcore caches the IL symbol graph and vanilla/DLC def snapshot per RimWorld build. After a RimWorld update (or if `subcore src` or `subcore def` returns unexpected results), check what is cached:

```bash
subcore index --status
```

Rebuild the current RimWorld build's index from scratch:

```bash
subcore index --force
```

Add `--mods` if you also want to refresh indexed 1.7 mod assemblies.

If older cached builds are taking up disk space, prune them while keeping your current build:

```bash
subcore index --prune
```

Pass `--keep <n>` to retain more than one build, or `--build <build-key>` to delete a specific build.

## Still stuck? Reporting a bug

If `subcore doctor` and the steps above do not clear it up, open an issue on [GitHub](https://github.com/nmajestic/subcore/issues) and include:

1. Your **OS** (Linux distro or Windows version)
2. Your **AI assistant** (or note that you are using the CLI directly)
3. The output of `subcore doctor`
4. The exact error message (plus `subcore log` output if it happened during a test launch)
