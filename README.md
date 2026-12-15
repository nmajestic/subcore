# Subcore

Subcore is a RimWorld 1.7 modding toolkit for you and your AI coding assistant. Instead of guessing at vanilla XML names, digging through log walls, or sitting through full game restarts after every tweak, you can look up the real game on your machine, test changes in a safe sandbox, and reload them while RimWorld is running.

It works two ways: as a standalone command-line tool (`subcore`) you can drive yourself, and as an MCP server (`subcore-mcp`) paired with a companion in-game bridge mod (`Subcore.Link`) so your AI assistant can inspect the game, build, test, and debug right alongside you.

Subcore supports **RimWorld 1.7 (Waylith)** on **Linux (`x86_64`)** and **Windows (`x64`)**.

## What Subcore helps you do

- **Look up the real game instead of guessing.** Search vanilla and DLC XML defs, trace inheritance, and inspect real RimWorld C# types and methods straight from your local install.
- **Test without touching your real colonies.** Subcore launches RimWorld into isolated test profiles with their own mod lists and settings, so your personal saves and everyday load order stay untouched.
- **Hot-reload changes without restarting.** Push edited XML, textures, and even C# code into a running game through `Subcore.Link`, and inspect live state or capture screenshots on the spot.
- **Catch Harmony and cross-mod issues early.** Lint your mod, verify Harmony patches and transpilers, and check `LoadFolders.xml`, `MayRequire`, and XPath patches against other mods before players hit them.
- **Run repeatable scenarios and debug real saves.** Script seeded scenarios to verify gameplay and performance, or inspect and replay bug-report `.rws` saves in an isolated profile.
- **Stage clean Steam Workshop releases.** Validate metadata, update changelogs, and build a release zip with a clear manual upload checklist—Subcore never asks for your Steam credentials or uploads anything behind your back.

## Install

Install `subcore`, `subcore-mcp`, and `Subcore.Link`, and automatically configure any supported AI assistants already on your machine.

### Linux (`x86_64`)

```bash
curl -fsSL https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.sh | bash
```

### Windows (`x64`, PowerShell)

```powershell
irm https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.ps1 | iex
```

For offline downloads, custom paths, or a closer look at what the installer sets up, see [Getting started](docs/01-getting-started.md).

## A quick taste of the workflow

Once installed, verify your environment and take a brand-new mod from idea to running in RimWorld in a handful of commands:

```bash
# Check your RimWorld 1.7 install, .NET SDK, and AI assistant setup
subcore doctor

# Create a new XML mod ready to build and test
subcore new "Trail Rations" --template xml
cd TrailRations

# Run a fast preflight check before launching
subcore check --preflight

# Deploy to an isolated test profile and launch RimWorld
subcore deploy --launch

# Inspect the running game and read cleaned-up logs
subcore link overview
subcore log
```

If you work with an AI assistant, you do not need to memorize these commands—just describe what you want to build or fix, and your assistant can run the same loop for you.

## Works with your AI assistant

Run `subcore install` any time you add a new editor or assistant, then restart it. Subcore backs up existing config files before editing them and automatically sets up all 9 supported hosts:

- **Claude Code**
- **Claude Desktop** (Code tab for full modding, plus Chat tab for inspecting and launching)
- **Antigravity App**
- **Antigravity CLI (`agy`)**
- **T3 Code**
- **Codex CLI**
- **Cursor**
- **OpenCode**
- **VS Code**

See [Getting started](docs/01-getting-started.md) for what each host installs, and [Working with AI assistants](docs/03-working-with-ai-assistants.md) for prompts, skills, specialist helpers, and `AGENTS.md` setup.

## Where to go next

| I want to | Read |
| --- | --- |
| Install Subcore and verify my setup | [Getting started](docs/01-getting-started.md) |
| Understand the whole toolkit from end to end | [The complete guide](docs/02-complete-guide.md) |
| Set up Claude, Cursor, Antigravity, T3 Code, or another host | [Working with AI assistants](docs/03-working-with-ai-assistants.md) |
| Walk through creating and testing a mod step by step | [Build your first mod](docs/04-your-first-mod.md) |
| Hot-reload changes, inspect live state, and debug `.rws` saves | [Live testing and debugging](docs/05-live-testing-and-debugging.md) |
| Write repeatable scenarios and check cross-mod compatibility | [Scenarios and compatibility](docs/06-scenarios-and-compatibility.md) |
| Configure paths, test profiles, and safety boundaries | [Configuration and safety](docs/07-configuration-and-safety.md) |
| Look up a command or flag quickly | [Command cheat sheet](docs/08-command-cheat-sheet.md) |
| Fix an install, launch, or link hiccup | [Troubleshooting](docs/09-troubleshooting.md) |

## Contributing, changelog, and license

Want to report a bug, suggest an improvement, or send a pull request? Read [CONTRIBUTING.md](CONTRIBUTING.md). To see what changed in each release, check [CHANGELOG.md](CHANGELOG.md).

Subcore is released under the [MIT License](LICENSE).

RimWorld is a trademark of Ludeon Studios. Subcore is an independent community development tool and is not endorsed by, affiliated with, or sponsored by Ludeon Studios. Subcore does not distribute any RimWorld assemblies, decompiled code, or game assets.
