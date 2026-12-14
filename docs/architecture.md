# Architecture Overview

Subcore is a .NET 10 solution organized into four main projects plus embedded host plugin content:

```text
Subcore.Cli (subcore) ──┐
                        ├──▶ Subcore.Core ◀── Hosts/Content/ (embedded plugins)
Subcore.Mcp (subcore-mcp)┘         │
                                   │ Unix socket JSON-RPC
                                   ▼
                             Subcore.Link (in-game RimWorld 1.7 mod)
```

## Projects

### `Subcore.Core`

The core library containing all domain logic, with zero CLI or MCP transport coupling:
- **`Index/`:** On-demand local RimWorld C# decompilation (`ICSharpCode.Decompiler`) and SQLite symbol graph (`Microsoft.Data.Sqlite`) for fast queries.
- **`Defs/`:** XML `Def` loading, inheritance resolution, validation, and XPath `PatchOperation` dry-run engine.
- **`Patching/`:** Harmony 3.0 patch checking, conflict detection, IL viewing, and transpiler dry-run worker.
- **`Link/`:** Unix domain socket client (`LinkClient`) and socket path management (`LinkSocketPaths`).
- **`Scenarios/`:** YAML/JSON scenario parser (`ScenarioParser`) and assertion evaluator (`ScenarioAssertionEvaluator`).
- **`Diff/` & `Lint/`:** C#/Def diffing and pre-release mod linting.
- **`Scaffold/`, `Docs/`, `Publish/`, `Release/`:** Mod scaffolding/adoption, documentation generation, Workshop release prep, and self-update support.
- **`Build/`, `Launch/`, `Logs/`, `Mods/`, `Hosts/`, `Configuration/`:** `dotnet` build orchestration, RimWorld 1.7 process management, log scrubbing/summarization, isolated test profiles, and host detection/installation.

### `Subcore.Link`

A single, zero-dependency DLL mod (`Subcore.Link.dll`) compiled against `Krafs.Rimworld.Ref` (`ExcludeAssets="runtime"`, `<DebugType>none</DebugType>`) and shipped inside the release's `link/` directory.
- Remains inert unless `SUBCORE_LINK=1` and `SUBCORE_LINK_SOCKET` are set by `subcore launch`.
- Auto-discovers `ILinkCommandModule` implementations from the assembly and serves them over a `0600` user-only Unix socket JSON-RPC server (`Handlers/` for state, actions, fast-sim, TPS profiling, XML hot-reload, Harmony runtime inspection, and capture).

### `Subcore.Cli`

A thin `System.CommandLine` frontend (`subcore`) that parses arguments, resolves configuration, invokes `Subcore.Core` services, and formats human-readable or `--json` output.

### `Subcore.Mcp`

A stdio MCP server (`subcore-mcp`) built on `ModelContextProtocol` and `Microsoft.Extensions.Hosting`:
- Exposes compact, action-routed tools (`subcore_config`, `subcore_def`, `subcore_dev`, `subcore_harmony`, `subcore_log`, `subcore_src`, `subcore_status`, `subcore_verify`) and MCP prompts.
- Enforces a strict token/byte budget in automated tests (`< 8192` UTF-8 bytes for the serialized `ListTools` array and `< 1024` bytes for `ServerInstructions`).

### Embedded Native Plugin Bundles (`Hosts/Content/`)

`src/Subcore.Core/Hosts/Content/` stores the shared skills, references, rules, and specialist subagent definitions. `PluginBundle` packages these into the native plugin layouts expected by Claude Code (`~/.claude/skills/subcore/`), Claude Desktop (Code tab + `claude_desktop_config.json`), Antigravity App, and Antigravity CLI (`~/.gemini/config/plugins/subcore/`).
