# Security and Autonomy

Subcore is designed for fast, autonomous mod iteration while keeping host configurations, game saves, and Steam Workshop releases protected by explicit boundaries.

## Default Autonomy vs. Tightening Permissions

Out of the box, Subcore grants your AI host full autonomy over the local mod development loop:
- **Read & analyze:** Query decompiled RimWorld C# symbols (`subcore_src`), XML defs (`subcore_def`), Harmony conflicts (`subcore_harmony`), logs (`subcore_log`), and status (`subcore_status`).
- **Build, deploy & test:** Build C# projects, deploy to isolated test profiles, launch RimWorld 1.7, and run in-game inspections (`subcore_dev`, `subcore_config`).

If you want stricter human-in-the-loop approval in any MCP host, you can configure permission prompts using two built-in mechanisms:

1. **MCP Tool Annotations:** Every `subcore-mcp` tool declares standard MCP hints:
   - **Read-only (`readOnlyHint: true`, `destructiveHint: false`):** `subcore_status`, `subcore_log`, `subcore_src`, `subcore_def`, `subcore_verify`, `subcore_harmony`. Safe to auto-approve everywhere.
   - **Mutating (`readOnlyHint: false`, `destructiveHint: false`):** `subcore_config` (`idempotentHint: true`) and `subcore_dev` (`idempotentHint: false`). Configure your host to prompt on non-read-only tools if you want confirmation before builds, deploys, or launches.
2. **User-Only Slash Commands:** High-impact workflows such as `/adopt` and `/publish` are reserved for explicit user invocation so an agent cannot adopt external repositories or prepare public Workshop releases unprompted.

---

## Subcore Link Socket Safety

`Subcore.Link` provides an in-process JSON-RPC bridge inside RimWorld 1.7:
- **Inert by default:** If `Subcore.Link.dll` is present in a normal RimWorld session, it does nothing unless both `SUBCORE_LINK=1` and `SUBCORE_LINK_SOCKET` are set by `subcore launch`.
- **User-only Unix socket:** Socket paths are allocated under `$XDG_RUNTIME_DIR/subcore` (falling back to `/tmp/subcore-<uid>` if the path would exceed Linux's 100-byte `sun_path` safety limit). The socket directory is restricted to `0700` and the socket file itself to `0600` (owner read/write only), preventing other local users from connecting.

---

## Untrusted-Mod & Workspace Safety

- **Projects-root scoping:** Subcore scopes mod discovery and operations to your configured `projectsDir` (with explicit `ignoreProjects` exclusions in `~/.config/subcore/config.json`).
- **Backup before edit:** `subcore install` and `subcore uninstall` always copy existing host configuration files (such as `claude_desktop_config.json`) to a timestamped `.bak.<timestamp>` file before writing changes.
- **Isolated test profiles:** Test launches write `ModsConfig.xml` and game state inside dedicated per-profile directories rather than mutating your personal RimWorld save and mod list.
- **Deploy ownership marker:** `subcore deploy` writes `.subcore-deploy.json` inside each deployed mod folder and refuses to overwrite a folder that lacks a matching marker for that `packageId`, protecting manually installed or third-party mods.
- **Manual-only Steam Workshop uploads:** In v1.0.0, `subcore publish` validates the mod, updates metadata/changelogs, builds a deterministic release package, and prints a manual upload checklist. Subcore never stores Steam credentials or runs automated Workshop uploads.

---

## Disclaimer

RimWorld is a trademark of Ludeon Studios. Subcore is an independent community development tool and is not endorsed by, affiliated with, or sponsored by Ludeon Studios.
