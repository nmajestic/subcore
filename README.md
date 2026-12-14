# subcore

Agentic development kit for RimWorld 1.7 modding on Linux.

## Docs

- [v0.1.0 findings](docs/findings/v0.1.0.md): what the research spike found about RimWorld 1.7 on
  Linux, and how it shapes the rest of the plan. Start here.
- [Research docs](docs/research/) and [Harmony 3.0 notes](docs/harmony/harmony-3.md): the evidence
  behind the findings, one doc per research issue.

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

## Working on a mod

Run these in a mod's repo, or pass its folder. A mod repo is any folder with `About/About.xml`.

| Command | What it does |
| --- | --- |
| `subcore build` | Builds the mod in Release. Warnings are errors. |
| `subcore test` | Builds the mod and runs its tests. |
| `subcore format` | Formats the C# code. `--check` only reports. |
| `subcore check` | Checks formatting, shaders, the build, the tests and the DLLs that ship. Use it as the CI gate. |
| `subcore package` | Builds and tests, then writes a release zip to `artifacts/`. |

`--compact` prints one line plus the details of anything that fails, and `--json` prints one JSON
object. A failure gives exit code 1.

Subcore builds the solution in the repo root or in `Source/`, or every project when there is none.
Builds use whatever the mod's projects reference. With `--game-refs` Subcore passes them the
installed game's folder as `RimWorldDir` and the Harmony mod's folder as `HarmonyDir`.

Shaders are checked with `glslangValidator`, from the `glslang` package. Without it the check is
skipped, unless you pass `--require-shaders`.

Only files that players need are packaged: `About`, `LoadFolders.xml`, the content folders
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

## Development

Needs the .NET 10 SDK. Building and testing does not need RimWorld.

```
dotnet format --verify-no-changes
dotnet build -c Release -warnaserror
dotnet test -c Release
```

Run the CLI from source with `dotnet run --project src/Subcore.Cli -- config`.

CI runs the same three commands on every push and pull request, then checks and packages every
fixture mod.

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
