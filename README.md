<p align="left">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/subcore-logo-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/subcore-logo-light.svg" />
    <img alt="Subcore" src="docs/assets/subcore-logo-light.svg" height="56" />
  </picture>
</p>

Subcore is a RimWorld 1.7 modding toolkit built for both you and your AI coding assistant. Instead of guessing at vanilla XML tags, scrolling through massive log files, or waiting through full game restarts after every small tweak, you can inspect the real game on your machine, test changes in an isolated sandbox, and reload them while RimWorld is running.

You can use Subcore in two ways: directly from your terminal with the `subcore` CLI, or through your AI assistant via the `subcore-mcp` server and the bundled `Subcore.Link` in-game bridge mod. Subcore supports **RimWorld 1.7 (Waylith)** on **Linux (`x86_64`)** and **Windows (`x64`)**.

## What Subcore helps you do

- **Look up the real game instead of guessing.** Search vanilla and DLC XML defs, trace `ParentName` inheritance, and inspect real RimWorld C# types, callers, and methods straight from your local install.
- **Test without risking your real colonies.** Subcore boots RimWorld into isolated test profiles with their own mod lists, settings, and saves. Your personal colonies and everyday load order stay completely untouched.
- **Hot-reload edits without restarting.** Push updated XML defs, textures, and eligible C# method edits into a running test game over `Subcore.Link`, then inspect live state or grab PNG screenshots right away.
- **Catch Harmony and cross-mod issues early.** Lint your mod, verify Harmony 3.0 patches and transpilers, and check `LoadFolders.xml`, `MayRequire`, and XPath patches across DLC and mod-list combinations before players run into them.
- **Run repeatable scenarios and debug real saves.** Script deterministic seeded scenarios to verify gameplay and TPS budgets, or inspect and replay bug-report `.rws` saves safely in an isolated profile.
- **Stage clean Steam Workshop releases.** Validate metadata, bump versions, strip dev-only files, and package a release zip alongside a manual upload checklist. Subcore never asks for your Steam credentials or uploads anything behind your back.

## Install

The install script installs `subcore`, `subcore-mcp`, and `Subcore.Link`, then automatically registers Subcore with every supported AI assistant already on your machine.

### Linux (`x86_64`)

```bash
curl -fsSL https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.sh | bash
```

### Windows (`x64`, PowerShell)

```powershell
irm https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.ps1 | iex
```

For offline installs, custom install paths, or a closer look at what the installer sets up, read [Getting started](docs/01-getting-started.md).

## A quick taste of the workflow

Once installed, you can verify your setup and take a brand-new mod from an empty folder to a live RimWorld test game in a handful of commands:

```bash
# Check your RimWorld 1.7 install, .NET SDK, Vulkan, and AI assistant setup
subcore doctor

# Create a new XML mod in the current folder, ready to build and test
subcore new "Trail Rations" --template xml --dir .
cd TrailRations

# Catch XML, patch, Harmony, and lint mistakes before launching
subcore check --preflight

# Deploy to an isolated test profile and launch RimWorld
subcore deploy --launch

# Inspect the running colony and read mod-grouped logs
subcore link overview
subcore log
```

Without `--dir`, `subcore new` puts the mod in your projects folder (`~/Projects` by default) and prints where it went. If you plan to work with an AI assistant, keep the mod inside that folder, because Subcore's assistant tools refuse to change mods outside it.

> **Tip:** Working with an AI assistant? You do not need to memorize these commands. Describe what you want to build or fix in plain English, and your assistant can run the same lookup, preflight, launch, and log loop for you.

## Works with your AI assistant

Run `subcore install` any time you add a new editor or assistant, then restart it (or start a new thread in T3 Code). Subcore saves a timestamped backup before touching any existing config file and automatically configures all 9 supported hosts:

- **Claude Code**
- **Claude Desktop** (Code tab for full modding, plus Chat tab for inspecting and launching)
- **Antigravity App**
- **Antigravity CLI (`agy`)**
- **T3 Code**
- **Codex CLI**
- **Cursor**
- **OpenCode**
- **VS Code**

Subcore ships **25 RimWorld 1.7 skills** (including a vanilla-measured `textures` guide) and **11 specialist subagents**. Run `subcore config` in a terminal to open the interactive configuration screen (with automatic plain-text fallback for scripts and CI) to manage paths, test profiles, AI hosts, and opt-in **role-based model routing** with built-in model dropdowns and per-role thinking levels. You can also manage routing and opt-in **parallel work** directly from the CLI with `subcore config roles` and `subcore config parallel`.

See [Getting started](docs/01-getting-started.md) for what each host installs, and [Working with AI assistants](docs/03-working-with-ai-assistants.md) for copy-paste prompts, skills, specialist helpers, and `AGENTS.md` setup.

## Where to go next

| I want to | Read |
| --- | --- |
| Install Subcore and verify my setup | [Getting started](docs/01-getting-started.md) |
| Understand the whole toolkit from end to end | [The complete guide](docs/02-complete-guide.md) |
| Set up Claude, Cursor, Antigravity, T3 Code, or another host | [Working with AI assistants](docs/03-working-with-ai-assistants.md) |
| Build and hot-reload a working mod step by step | [Build your first mod](docs/04-your-first-mod.md) |
| Hot-reload edits, inspect live state, and debug `.rws` saves | [Live testing and debugging](docs/05-live-testing-and-debugging.md) |
| Write repeatable scenarios and check cross-mod compatibility | [Scenarios and compatibility](docs/06-scenarios-and-compatibility.md) |
| Configure paths, test profiles, and safety boundaries | [Configuration and safety](docs/07-configuration-and-safety.md) |
| Look up a command, flag, or MCP tool quickly | [Command cheat sheet](docs/08-command-cheat-sheet.md) |
| Fix an install, launch, Vulkan, or Link issue | [Troubleshooting](docs/09-troubleshooting.md) |

## Contributing, changelog, and license

Want to report a bug, suggest an improvement, or open a pull request? Read [CONTRIBUTING.md](CONTRIBUTING.md). To see what changed in each release, check [CHANGELOG.md](CHANGELOG.md).

Subcore is released under the [MIT License](LICENSE).

RimWorld is a trademark of Ludeon Studios. Subcore is an independent community development tool and is not endorsed by, affiliated with, or sponsored by Ludeon Studios. Subcore does not distribute any RimWorld assemblies, decompiled code, or game assets.
