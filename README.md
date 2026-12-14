# subcore

Agentic development kit for RimWorld 1.7 modding on Linux.

## Docs

- [v0.1.0 findings](docs/findings/v0.1.0.md): what the research spike found about RimWorld 1.7 on
  Linux, and how it shapes the rest of the plan. Start here.
- [Research docs](docs/research/) and [Harmony 3.0 notes](docs/harmony/harmony-3.md): the evidence
  behind the findings, one doc per research issue.
- [Host registration research](docs/research/eng-943-host-registration.md) and
  [MCP schema budget](docs/research/eng-945-mcp-schema-budget.md): how Subcore integrates with
  AI coding hosts and keeps MCP context overhead small.

## Configuration

`subcore config` shows the folders Subcore uses and where each one comes from. It finds RimWorld
through a native Steam install, so most setups need no configuration.

To override a folder, use the first of these that fits:

| Folder | Option | Environment variable | Key in the config file |
| --- | --- | --- | --- |
| RimWorld install | `--game-dir` | `SUBCORE_GAME_DIR` | `game_dir` |
| Where mods are deployed (default: `Mods` in the game folder) | `--mods-dir` | `SUBCORE_MODS_DIR` | `mods_dir` |
| Where your mod repos are (default: `~/Projects`) | `--projects-dir` | `SUBCORE_PROJECTS_DIR` | `projects_dir` |

An option beats a variable, and a variable beats the config file. The config file is
`~/.config/subcore/config.json`:

```json
{
  "projects_dir": "~/Code/rimworld",
  "game_dir": "/games/SteamLibrary/steamapps/common/RimWorld"
}
```

## Edit, deploy, test

Save your changes, then run this in the mod's repo:

```
$ subcore deploy --launch --compact
PASS deploy my.mod: build, test, hygiene, deploy (/games/SteamLibrary/steamapps/common/RimWorld/Mods/my.mod) (4.2s)
PASS launch my.mod: map ready in 16.4s (pid 12345, profile default)
my.mod: 1 error. The game (started 2030-01-02 10:00) is still running.

my.mod:
[1] Exception ticking Ann (at (10, 0, 12)): System.NullReferenceException: Object reference not set to an instance of an object.
    at Verse.Thing.Destroy < MyMod.Trap.Spring (Trap.cs:12) < MyMod.Trap.Tick (Trap.cs:7)
```

It builds, tests and deploys the mod, restarts the test game with it, and shows the errors in the
game's log. Fix the error and run it again, or add `--watch` to do this each time you save a file. See
[Deploying and launching together](#deploying-and-launching-together).

## Working on a mod

Run these in a mod's repo, or pass its folder. A mod repo is any folder with `About/About.xml`.

| Command | What it does |
| --- | --- |
| `subcore build` | Builds the mod in Release. Warnings are errors. |
| `subcore test` | Builds the mod like `subcore build`, and runs its tests. |
| `subcore format` | Formats the C# code. `--check` only reports. |
| `subcore check` | Checks formatting, shaders, the build, the tests and the DLLs that ship. Use it as the CI gate. |
| `subcore package` | Builds and tests, then writes a release zip to `artifacts/`. |
| `subcore deploy` | Builds and tests, then installs the mod in the game. `--launch` also restarts the test game. See [Deploying a mod](#deploying-a-mod). |
| `subcore launch` | Starts a test game with the deployed mod. See [Launching a test game](#launching-a-test-game). |

`subcore log` shows the errors of the last test game, and `subcore stop` closes it. See
[Reading the game's log](#reading-the-games-log) and [Stopping test games](#stopping-test-games).

`--compact` prints one line plus the details of anything that fails. For scripts and agents there are
also [exit codes and JSON output](#exit-codes-and-json).

Subcore builds the solution in the repo root or in `Source/`, or every project when there is none.
Builds use whatever the mod's projects reference. With `--game-refs` Subcore passes them the
installed game's folder as `RimWorldDir` and the Harmony mod's folder as `HarmonyDir`.

Shaders are checked with `glslangValidator`, from the `glslang` package. Without it the check is
skipped, unless you pass `--require-shaders`.

Only files that players need are packaged and deployed: `About`, `LoadFolders.xml`, the content folders
(`Assemblies`, `Defs`, `Languages`, `Patches`, `Shaders`, `Sounds`, `Textures`), and the load
folders. An optional `subcore.json` in the repo root changes the defaults:

```json
{
  "folder": "MyMod",
  "solution": "Source/MyMod.slnx",
  "extra_files": ["LICENSE"]
}
```

| Key | Meaning | Default |
| --- | --- | --- |
| `folder` | The name of the mod's folder, in the zip and in the game. | The packageId |
| `solution` | The solution or project to build. | Found as above |
| `extra_files` | Files and folders to ship on top of the standard ones. | None |

## Deploying a mod

`subcore deploy` builds and tests the mod in the current folder, then installs the files players
need in the game's mods folder. Pass a path to deploy another mod, and `--no-build` or `--no-test`
to skip a step.

The mod goes in a folder named after its packageId, so every checkout of a mod deploys to the same
place.

Deploying replaces the whole folder: files you removed from the mod are gone from the game too.
The new copy is swapped in only once it is complete, so a failed deploy leaves the old one as it
was, and a running game keeps the files it has loaded.

Subcore marks the folders it makes with a `.subcore-deploy.json` file, and only replaces those.
It stops when something else is in the way: a folder it did not make, a deploy of a different mod
under the same folder name, or another copy of the mod under any folder name, because the game
would see the mod twice. Pass `--takeover` to delete what is in the way and deploy. If that is a
link, only the link goes. Subcore never deletes a source repo that is inside the mods folder.

`subcore deploy --watch` keeps running and deploys again when you save a file. It prints one line
per deploy, plus the errors when something fails. Only C# changes start a build and the tests, and
other changes are just copied. Add `--no-test` when your tests are slow.

`subcore deploy --all` deploys every mod in your projects folder, and ends with a line that lists
what was deployed and what failed. A mod that fails does not stop the rest. Two folders with the
same mod, such as a backup, both fail, because Subcore cannot tell which one you want. Name the
folders to leave out in the [config file](#configuration):

```json
{
  "ignore_projects": ["mymod-backup"]
}
```

## Launching a test game

`subcore launch` starts the game with the mod in the current folder, waits until a test map has
loaded, and prints one line:

```
PASS launch my.mod: map ready in 16.4s (pid 12345, profile default)
```

It launches the copy in the game's `Mods` folder, so run `subcore deploy` first, or do both with
[`subcore deploy --launch`](#deploying-and-launching-together). It refuses to launch when `mods_dir`
points to another folder, because the game does not read that.

The mods the mod depends on, its load order and the DLCs are worked out for you. Subcore adds one mod
of its own, Subcore Link, which reports when the game is ready.

| Option | What it does |
| --- | --- |
| `--no-map` | Stops at the main menu, which is faster. |
| `--profile <name>` | Uses another test setup, see below. |
| `--strict` | Fails when a mod does not list 1.7 as supported. Otherwise that is a warning. |
| `--restart` | Closes the test game that is running first. |
| `--window visible` | Gives the game a window. |
| `--timeout <seconds>` | How long loading may take. The default is 180. |
| `--wait` | Keeps running until the game closes. |

Test games are silent, have no window, and never touch your own saves, settings or mod list. Only
one can run at a time. A game you started yourself does not count and is left alone.

The game stays open in the background when Subcore is done, until you run `subcore stop`. With
`--wait` Subcore stays too, until the game closes. Ctrl+C closes the game, both while it loads and
during `--wait`, so no hidden game is left behind.

A launch fails when the game crashes, closes early, hangs, drops its mods, or does not load a mod
that was asked for. Subcore then says what went wrong and where the log is, and closes the game.

The game does not load while its window is hidden or on another workspace. With `--window visible`
Subcore brings the window to the front on the niri compositor. Elsewhere, keep it visible yourself
until the game is ready.

A profile is a named test setup with extra mods to load. Add profiles to the
[config file](#configuration):

```json
{
  "profiles": {
    "with-library": { "mods": ["author.library", "author.othermod"] }
  }
}
```

Each profile has its own game settings, saves and logs, in `~/.cache/subcore/profiles`. Without
`--profile` the name is `default`, which you can also add to the file.

## Deploying and launching together

`subcore deploy --launch` does what `subcore deploy`, `subcore launch --restart` and `subcore log` do,
one after the other. The log is read five seconds after the map is ready, or one second after the menu
is with `--no-map`. For errors that come later, run `subcore log` again. The game stays open until the
next launch or `subcore stop`, but Ctrl+C before the log is shown closes it.

It takes all options of `deploy` except `--all`, because it works on one mod. From
[`launch`](#launching-a-test-game) it takes `--no-map`, `--profile`, `--strict`, `--window` and
`--timeout`, which only work together with `--launch`.

The test game that is running is only closed when the new one can start:

| What goes wrong | What happens to the games | Exit code |
| --- | --- | --- |
| The profile does not exist, or `mods_dir` is not the game's `Mods` folder | Nothing is built, and the running game stays open. | 1 |
| The mod does not build | The running game stays open. | 2 |
| The tests, the check of the DLLs or the install fails | The running game stays open. | 1 |
| A mod that yours depends on is not installed, or `--strict` finds a mod that does not support 1.7 | The mod is deployed, but the running game stays open. | 1 |
| The game does not start, crashes while it loads, or is not ready in time | The running game was closed, and the new one is closed too. | 3 |
| The log has errors of your mod, or the game crashes just after it is ready | The new game stays open, unless it crashed. | 4 |

When the game starts but does not get ready, Subcore shows what went wrong and also the errors in its
log, which often say why.

With `--watch` Subcore deploys and restarts the game each time you save a file:

- A change you save while the game loads is not lost. The game finishes loading first, then Subcore
  deploys the change and restarts the game.
- After a failed build the game from before stays open, and Subcore waits for the next change. It also
  keeps watching when something else fails, and the table says which game is open then.
- Ctrl+C ends the watch and closes the game it started, also while that loads.

## Reading the game's log

`subcore log` shows what went wrong in the last test game. It only prints errors and warnings, and
puts the mod under test first:

```
my.mod: 2 errors, 1 warning; other mods: 1 error. The game (started 2030-01-02 10:00) closed cleanly.

my.mod:
[2] warning: The helper is slow
    logged by MyMod.Helper.Run
[3] 41x similar Exception ticking Ann (at (10, 0, 12)): System.NullReferenceException: Object reference not set to an instance of an object.
    at Verse.Thing.Destroy < MyMod.Trap.Spring (Trap.cs:12) < MyMod.Trap.Tick (Trap.cs:7)
[4] Root level exception in Update(): System.InvalidOperationException: The trap has no map
    at MyMod.TickPatch.Postfix (postfix on Verse.Map.MapPostTick)

other.mod:
[1] Could not load Texture2D at 'Other/Missing' for def 'OtherPlank' in any active mod or in base resources.
```

An item without `warning:` is an error. The line below it is the code to look at: the mod's own
methods and the game method they called, where `<` means "called by". A crash, or the game dropping
the mod list, comes first as the root cause. To see the file and line of your methods, set
`<DebugType>embedded</DebugType>` in the mod's project, because a deploy leaves `.pdb` files out.

Errors that differ only in numbers, ids or the names of things in the game are one item, marked
`similar`. The output fits on about one screen. When there is more, the last line says what was left
out.

| Option | What it does |
| --- | --- |
| `--full <number>` | Shows one item complete, with the whole stack and the other messages it stands for. The numbers stay the same for the same run. |
| `--mod <name>` | Only shows one mod. Takes a package id or a name, in any case. |
| `--all` | Shows everything the game and the mods logged, without a limit. The engine's own messages are only counted. |
| `--follow` | Shows each new problem while the game runs, and ends when the game does. Crashes and patches Harmony refused come at the end. |
| `--profile <name>` | Looks in this profile. The default is the one with the newest run. |

## Stopping test games

`subcore stop` closes every test game that Subcore started, and never touches a game you started
yourself. It prints one line per game, after the name of its profile:

| Line | Meaning |
| --- | --- |
| `closed normally` | The game closed when it was asked to. |
| `forced` | The game hung. It was killed after 15 seconds. |
| `had already crashed` | The game crashed. The line ends with the path of the crash report, if there is one. |

A crashed game is left alone until its crash report is complete, which takes a few seconds. If that
does not finish, the game is killed, and the line says so. A game that crashed earlier and is gone
does not count as running.

The exit code is 0 when no test game is left, also when one had to be killed or had crashed, or when
none was running. It is 1 when a game could not be stopped.

Do not share a crash report as it is. Its `core` file is a dump of the game's memory, which can hold
private data such as login tokens.

## Exploring RimWorld source

Subcore indexes RimWorld's managed assemblies and XML defs into a per-build SQLite symbol graph and
decompiled C# cache under `~/.cache/subcore/index/<build>/`.

| Command | What it does |
| --- | --- |
| `subcore index` | Builds or inspects the current build's symbol graph and decompiled source (`--status`, `--prune`, `--lazy`, `--mods`). |
| `subcore src <action> <target>` | Queries the symbol graph (`find`, `type`, `callers`, `callees`, `refs`, `overrides`, `subtypes`, `source`). |
| `subcore def <action> [target]` | Queries, resolves, traces, and validates XML defs (`find`, `show`, `fields`, `usage`, `refs`, `check`). |
| `subcore patch test [target]` | Dry-runs XML patch operations against loaded defs for a mod or single patch `.xml` file. |
| `subcore harmony <il\|patch new\|patch check\|conflicts\|transpile match>` | Inspects compact IL, generates Harmony 3.0 skeletons, validates patches, scans conflicts, and tests/dry-runs transpilers. |

`subcore src` auto-indexes on first use (and decompiles types on demand when indexed with `--lazy`).
`subcore src source` returns a single member by default; pass `--whole-type` (and optional
`--lines start:end`) to read a type file.

## Exit codes and JSON

Every command uses the same exit codes:

| Code | Meaning |
| --- | --- |
| 0 | Success |
| 1 | Any other failure: tests, formatting, shaders, the DLLs that ship, installing, a missing folder or dependency, or a wrong command line |
| 2 | The mod does not build |
| 3 | The game did not start, did not finish loading, or crashed or was killed during `launch --wait` |
| 4 | The game's log has errors of the mod under test, or the game crashed or dropped the mod list |

A mod that does not build gives 2 from every command that builds it. `check` also gives 2 when
something else is wrong as well, and `deploy --all` gives 2 when at least one mod does not build.
`deploy --watch` keeps running after a failed deploy. It gives 0 when you stop it with Ctrl+C, and 1
when it cannot start or keep watching.

`log` gives 4 whichever items you ask for, and also while the game still runs. Errors of other mods,
and errors that nothing connects to a mod, are only counted.

`deploy --launch` uses the codes of all three commands it stands for. The
[table above](#deploying-and-launching-together) says when it gives which.

Every command takes `--json`. It then prints one JSON object on standard output and nothing else,
even when the command line is wrong. `deploy --watch` prints one object per deploy, each on its own
line, and `log --follow` prints one per new problem and then the result. Every object has these keys:

| Key | Meaning |
| --- | --- |
| `command` | The command's name, or null when you did not name one that exists |
| `ok` | Whether everything worked |
| `error` | The problem that stopped the command, or null. A step that fails is not here but in `steps`, and errors in the game's log are in `log`. |

The rest depends on the command:

- The commands that work on one mod add `mod` and `steps`. Each step has a `name`, a `status`
  (`passed`, `skipped` or `failed`), a `detail`, the `output` of a failure, `warnings` and `seconds`.
- `deploy --all` adds `mods`, with one such object per mod, and `ignored`.
- `launch` adds `mod`, `profile`, `pid`, `load_seconds`, `log`, `crash_report`, `active_mods` and
  `warnings`. What is not known after a failure is null. With `--wait` the object comes when the game
  has closed.
- `config` adds `config`, `game`, `version`, `steam_build`, `mods`, `projects` and `warnings`. A folder
  has a `path` and a `source`, and is null when there is a problem with it.
- `log` adds `tested_mod`, `state` (`starting`, `running`, `closed_cleanly`, `crashed` or `killed`),
  `started`, `counts`, `items`, `left_out` (how many items did not fit) and `engine` (how many messages
  each part of the engine logged). An item has a `number`, `count`, `severity`, `root_cause`, `mod`,
  `message` and `stack`. `--full` and `--follow` have one `item` instead.
- `deploy --launch` adds `launch` and `log` next to `mod` and `steps`, with the keys that `launch` and
  `log` add themselves. Both are null when the deploy failed. `log` is also null when the game did not
  start or wrote no log. With `--watch` each object comes when its launch is done.
- `stop` adds `games`. Each has a `profile`, an `outcome` (`normal`, `forced` or `crashed`), the path of
  the `crash_report` or null, and `crash_killed`, which is true when a crashed game had to be killed.

An error that comes before the command starts, such as a wrong command line or a profile that does not
exist, has only the first three keys.

## AI hosts and MCP

Subcore ships an MCP server (`subcore-mcp`) and native host plugins so AI coding agents can run the
build, deploy, launch, and log loop directly.

### Installing and checking hosts

| Command | What it does |
| --- | --- |
| `subcore install` | Detects installed hosts and registers Subcore plugins and MCP server entries. |
| `subcore uninstall` | Removes Subcore's plugins and MCP entries cleanly (`--purge` also deletes `~/.config/subcore/config.json`). |
| `subcore doctor` | Checks detected hosts, install methods, live `subcore-mcp` startup, paths, and prerequisites. |

`subcore install` is idempotent and never overwrites unrelated host settings:

| Host | Where Subcore installs | Notes |
| --- | --- | --- |
| Antigravity App & CLI | `~/.gemini/config/plugins/subcore/` | Native plugin with `rules/AGENTS.md`, `loop` skill, and `/test` command. |
| Claude Code & Claude Desktop (Code tab) | `~/.claude/skills/subcore/` | Native plugin with `loop` skill and `/subcore:test` command. |
| Claude Desktop (Chat) | `~/.config/Claude/claude_desktop_config.json` | Registers `subcore` under `mcpServers` after creating a timestamped backup. |

Claude Desktop's Cowork tab runs inside a QEMU/KVM VM and cannot launch RimWorld on the host; use
Claude Code, Claude Desktop's Code tab, Claude Desktop Chat, or Antigravity instead.

### MCP tools, skills, and `/test`

`subcore-mcp` exposes eight tools over stdio:

| Tool | Purpose |
| --- | --- |
| `subcore_status` | Reports version, resolved paths, active test game, or polls a background `op_id` with `wait_seconds` (up to 15). |
| `subcore_dev` | Runs `build`, `test`, `format`, `check`, `deploy` (optional `launch=true`), `launch`, `stop`, or `modlist`. |
| `subcore_log` | Returns the compact error/warning summary from the last test game; pass `entry_id` for one full stack trace. |
| `subcore_src` | Queries the RimWorld C# symbol graph (`find`, `type`, `callers`, `callees`, `refs`, `overrides`, `subtypes`, `source`). |
| `subcore_def` | Queries, resolves, and validates RimWorld XML defs (`find`, `show`, `fields`, `usage`, `refs`, `check`). |
| `subcore_verify` | Dry-runs RimWorld XML XPath patches against loaded defs (`patch_test`). |
| `subcore_harmony` | Harmony 3.0 tooling (`il`, `patch_new`, `patch_check`, `conflicts`, `transpile_match`). |
| `subcore_config` | Inspects or updates `game_dir`, `mods_dir`, `projects_dir`, or named test `profiles`. |

- **Background operations & shared state:** `launch`, `deploy(launch=true)`, C# `deploy`, and cold
  `subcore_src` indexing exceeding 3 seconds return an `op_id` immediately so the agent can wait via
  `subcore_status(op_id, wait_seconds=15)`. Active test games are coordinated across CLI and MCP hosts
  via `$XDG_RUNTIME_DIR/subcore/session.json`.
- **Starter `loop` skill:** Teaches the agent the `build -> deploy -> launch -> log` workflow and
  references `references/dev-loop.md` on demand.
- **`source` skill:** Teaches the agent to use `subcore_src` symbol-graph queries and member-scoped
  source slices instead of scanning decompiled files.
- **`defs` skill:** Teaches the agent to use `subcore_def` (`find`, `show`, `fields`, `usage`, `refs`,
  `check`) to inspect, author, and validate RimWorld XML defs.
- **`patches` skill:** Teaches the agent to use `subcore_verify(action="patch_test")` to dry-run
  XPath patch operations against loaded defs.
- **`harmony` skill:** Teaches the agent to use `subcore_harmony` (`il`, `patch_new`, `patch_check`,
  `conflicts`, `transpile_match`) to author, validate, and conflict-scan Harmony 3.0 patches.
- **`/test` command:** Runs one full `deploy(launch=true)` + log summary round (`/test` in
  Antigravity, `/subcore:test` in Claude Code, and the `test` MCP Prompt in Claude Desktop Chat).

## Development

Needs the .NET 10 SDK. Building and testing does not need RimWorld.

```
dotnet format --verify-no-changes
dotnet build -c Release -warnaserror
dotnet test -c Release
```

Run the CLI from source with `dotnet run --project src/Subcore.Cli -- config`.

CI runs the same three commands on every push and pull request, then checks, packages and
deploys every fixture mod.

| Folder | Contents |
| --- | --- |
| `src/Subcore.Core` | Shared logic. The other two are thin front ends over it. |
| `src/Subcore.Cli` | The `subcore` command line. |
| `src/Subcore.Mcp` | The MCP server. |
| `tests/Subcore.Tests` | Unit tests, plus the smoke test below. |
| `tests/Harmony3Facts` | Checks that the documented Harmony 3 facts still hold. |
| `fixtures/` | Small original mods the tests run against. See [fixtures/README.md](fixtures/README.md). |

The smoke test needs a RimWorld 1.7 install, so it only runs on request and never in CI:

```
SUBCORE_GAME_DIR=/path/to/RimWorld dotnet test tests/Subcore.Tests --filter TestCategory=Smoke
```
