# RimWorld Mod Dev Loop Reference

## `subcore_dev` Actions & Options

| Action | Purpose | Key options |
| --- | --- | --- |
| `build` | Release build with `-warnaserror` | `mod`, `game_refs`, `code_style` |
| `test` | Build and run mod unit tests | `mod`, `game_refs` |
| `format` | Format C# code (`check_only=true` verifies only) | `mod`, `check_only` |
| `check` | Full CI gate: format, shaders, build, tests, assembly hygiene | `mod`, `game_refs`, `require_shaders` |
| `deploy` | Build, test, hygiene check, and atomic install to `Mods/` | `mod`, `launch`, `no_build`, `no_test`, `takeover`, `game_refs`, `profile`, `no_map`, `strict`, `show_window`, `timeout_seconds` |
| `launch` | Start isolated test game (`-quicktest -NoWindow`) | `mod`, `profile`, `no_map`, `strict`, `restart`, `show_window`, `timeout_seconds` |
| `stop` | Close every Subcore test game cleanly | none |
| `modlist` | Preview resolved load order without starting the game | `mod`, `profile`, `strict` |

## Long-Running Operations & Shared Session State

- `launch`, `deploy(launch=true)`, and C# `deploy` run asynchronously and return `op_id` immediately.
- Poll with `subcore_status(op_id=..., wait_seconds=15)`. States transition through `building` -> `testing` -> `deploying` -> `loading` -> `ready` or `failed`.
- Only one Subcore test game runs at a time, coordinated across CLI and MCP hosts via `$XDG_RUNTIME_DIR/subcore/session.json`.
- Test games stay running across MCP server restarts until `subcore_dev(action="stop")` or the next `restart=true` / `deploy(launch=true)`.

## Reading Logs Efficiently

- Always start with `subcore_log()` (compact summary). Tested-mod errors come first; repeated messages with different ids/coordinates are grouped as `similar`.
- Pass `entry_id=<number>` only for entries whose full stack trace or variant list you need. Entry numbers remain stable for the same run.
- Pass `mod="<packageId or name>"` to focus on one active mod.
- To include C# file names and line numbers in deployed DLL stack traces, set `<DebugType>embedded</DebugType>` in the mod `.csproj` (`.pdb` files are excluded from deploys).
- Never read, summarize, or upload `core` memory dumps inside crash `.zip` archives; report only the crash zip path.

## Named Test Profiles

Use `subcore_config(action="set", profile_name="<name>", profile_mods=["author.lib"])` to define reusable test setups with extra active mods, then pass `profile="<name>"` to `subcore_dev`.
