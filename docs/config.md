# Configuration Reference

Subcore reads a global user configuration file (`config.json`), an optional per-mod repository file (`subcore.json`), and environment variable overrides. All JSON keys use `snake_case`.

---

## Global User Config (`config.json`)

- **Default path:** `~/.config/subcore/config.json` (or `$XDG_CONFIG_HOME/subcore/config.json`)
- All fields are optional. Leading `~/` in paths is expanded to `$HOME`, and relative paths in `config.json` are resolved relative to the `config.json` directory.

### Fields

| Field | Type | Default | Description |
| --- | --- | --- | --- |
| `game_dir` | string? | `null` | RimWorld install folder. When unset, detected via Steam. |
| `mods_dir` | string? | `null` | Folder mods are deployed to. When unset, defaults to `<game_dir>/Mods`. |
| `projects_dir` | string? | `null` | Folder holding your mod repositories. When unset, defaults to `~/Projects` if it exists. |
| `docs_site_path` | string? | `null` | Path to the local documentation site repository or folder. |
| `ignore_projects` | list of strings | `[]` | Folder names in `projects_dir` that `subcore deploy --all` skips. |
| `profiles` | object | `{}` | Named test setups. Each key maps to `{ "mods": ["package.id", ...] }`. |
| `mcp_command` | string? | `null` | Explicit executable path for `subcore-mcp`, overriding auto-resolution. |
| `hosts` | object? | `null` | Per-host path overrides (`claude_code`, `claude_desktop`, `antigravity_app`, `antigravity_cli`, `t3_code`), each supporting `binary`, `plugin_dir`, and `config_file`. |

### `profiles` (`mods`)

Each entry under `profiles` defines a named `TestProfile` with a `mods` array of RimWorld `packageId`s to load on top of the mod under test. Only `default` works without being defined in `config.json`; referencing an unknown profile name raises an error.

```json
{
  "game_dir": "/home/user/.local/share/Steam/steamapps/common/RimWorld",
  "mods_dir": "/home/user/.local/share/Steam/steamapps/common/RimWorld/Mods",
  "projects_dir": "~/Projects",
  "docs_site_path": "~/Projects/rimworld-docs",
  "ignore_projects": ["archive", "scratch-mod"],
  "profiles": {
    "harmony": {
      "mods": ["brrainz.harmony"]
    },
    "combat": {
      "mods": ["brrainz.harmony", "jecrell.jecstools"]
    }
  }
}
```

### Path Resolution Precedence

For `game_dir`, `mods_dir`, and `projects_dir`, Subcore resolves paths in strict order:

1. **CLI flags:** `--game-dir`, `--mods-dir`, `--projects-dir`
2. **Environment variables:** `SUBCORE_GAME_DIR`, `SUBCORE_MODS_DIR`, `SUBCORE_PROJECTS_DIR`
3. **Config file:** `game_dir`, `mods_dir`, `projects_dir` in `config.json`
4. **Auto-detection / defaults:** Steam install (`game_dir`), `<game_dir>/Mods` (`mods_dir`), `~/Projects` (`projects_dir`)

If an explicitly configured path does not exist or is invalid, Subcore fails immediately instead of falling through to a lower-precedence source.

### `projects_dir` & Linked Git Worktrees

Autonomous mod operations enforce `projects_dir` as a security boundary. Linked git worktrees outside `projects_dir` (such as T3 Code worktrees at `~/.t3/worktrees/<repo>/<branch>/`) are permitted **only** when their bidirectional `.git` worktree pointer (`gitdir` in the worktree and the matching `<common-git-dir>/worktrees/<name>/gitdir` back-pointer) resolves to a parent repository that canonicalizes inside `projects_dir` and is not excluded by `ignore_projects`.

### CLI & MCP Usage

- **CLI (`subcore config`):** Prints the resolved `game_dir`, `mods_dir`, and `projects_dir` along with the source of each value. Pass `--json` for machine-readable output.
- **MCP (`subcore_config`):**
  - Read current config and resolved paths: `subcore_config(action="get")`
  - Update paths or profiles: `subcore_config(action="set", game_dir="...", mods_dir="...", projects_dir="...", profile_name="harmony", profile_mods=["brrainz.harmony"])` (pass `""` to clear a path override, or `remove_profile=true` to delete a profile).

---

## Per-Mod Repo Config (`subcore.json`)

Place an optional `subcore.json` in the root of a mod repository to customize how Subcore builds, packages, documents, and tests that mod.

| Field | Type | Default | Description |
| --- | --- | --- | --- |
| `folder` | string? | `null` | Name of the deployed mod folder. Defaults to the mod's `packageId`. |
| `solution` | string? | `null` | Solution or project file to build when the repository has more than one. |
| `extra_files` | list of strings | `[]` | Additional files or folders to ship alongside the standard mod outputs. |
| `docs_slug` | string? | `null` | URL slug for this mod's documentation site section. |
| `test_profile` | string? | `null` | Default test profile name to use when launching or testing this mod. |

```json
{
  "folder": "MyMod",
  "solution": "Source/MyMod.sln",
  "extra_files": ["README.md", "LICENSE"],
  "docs_slug": "my-mod",
  "test_profile": "harmony"
}
```

### Opt-In T3 Code Preset (`t3.json`)

Pass `--t3` to `subcore new`, `subcore adopt`, `subcore agents init`, or `subcore agents sync` to write a repo-root `t3.json` preset configured for RimWorld modding (`defaultThreadEnvMode: "worktree"` plus `subcore check`, `subcore deploy --launch`, `subcore scenario run`, and `subcore deploy --watch --hot-reload` scripts). Existing `t3.json` files are merged non-destructively unless `--overwrite` is passed.

---

## Environment Variable Overrides

| Variable | Scope | Description |
| --- | --- | --- |
| `SUBCORE_GAME_DIR` | Path override | Overrides `game_dir` (RimWorld install folder). |
| `SUBCORE_MODS_DIR` | Path override | Overrides `mods_dir` (deployed mods folder). |
| `SUBCORE_PROJECTS_DIR` | Path override | Overrides `projects_dir` (mod repositories folder). |
| `SUBCORE_INSTALL_DIR` | Updater | Overrides the target install directory used by `subcore update`. |
| `SUBCORE_LINK_SOCKET` | Internal launch | Set automatically by Subcore when launching a test game so `Subcore.Link` connects to the Link Unix socket. |
| `T3CODE_HOME` | Host base dir | Overrides the T3 Code base directory (default `~/.t3` on Linux, `%USERPROFILE%\.t3` on Windows); settings live at `<baseDir>/userdata/settings.json`. |
| `XDG_CONFIG_HOME` | XDG base dir | Config root (default `~/.config`). Must be an absolute path; relative values are ignored. |
| `XDG_CACHE_HOME` | XDG base dir | Cache root (default `~/.cache`). Must be an absolute path; relative values are ignored. |
| `XDG_RUNTIME_DIR` | XDG base dir | Runtime socket/session root (default `$TMPDIR/subcore-runtime-<user>`). Must be an absolute path. |
