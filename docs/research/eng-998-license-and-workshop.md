# ENG-998: License, Steam Workshop Upload, and Subcore Link Distribution Decisions

Linear: ENG-998 · Milestone v1.0.0

This document records the three v1.0.0 licensing and distribution decisions for Subcore (`subcore`, `subcore-mcp`, `Subcore.Core`) and `Subcore.Link`, together with a full license audit of every NuGet dependency in [`Directory.Packages.props`](../../Directory.Packages.props) and Ludeon EULA alignment notes.

> **Scope note:** `LICENSE` is intentionally **not** created here; it will be added in `ENG-1002` during final release preparation.

---

## Summary of v1.0.0 Decisions

| Topic | Decision | Scope |
| --- | --- | --- |
| **Software License** | **MIT License** | Both Subcore (`subcore`, `subcore-mcp`, `Subcore.Core`) and `Subcore.Link` |
| **Steam Workshop Upload** | **Manual in v1.0.0** | `subcore publish` prepares deterministic artifacts and prints a manual upload checklist; no SteamCMD automation |
| **Subcore Link Distribution** | **Bundled via `subcore install` (`link/`), NOT on Steam Workshop** | Shipped inside the release tarball's `link/` directory next to `subcore` / `subcore-mcp` |

---

## 1. License Audit & MIT vs. Apache-2.0 Decision

### 1.1 NuGet Dependency License Audit

All 10 centrally managed packages in [`Directory.Packages.props`](../../Directory.Packages.props) were audited against their `.nuspec` metadata and consuming project files (`Subcore.Core.csproj`, `Subcore.Cli.csproj`, `Subcore.Mcp.csproj`, `Subcore.Link.csproj`, `Subcore.Tests.csproj`, `Harmony3Facts.csproj`).

| Package | Version | Consuming Projects | License | Distributed in Release? | Notes |
| --- | --- | --- | --- | --- | --- |
| `ICSharpCode.Decompiler` | `11.3.0.10298` | `Subcore.Core` | `MIT` | Yes | Local on-demand / cached decompilation |
| `Lib.Harmony` | `3.0.0-rc.11` (`$(HarmonyVersion)`) | `Subcore.Core`, `Subcore.Tests`, `Harmony3Facts` | `MIT` | Yes | Andreas Pardeike (`LICENSE` in package) |
| `Microsoft.Data.Sqlite` | `10.0.16` | `Subcore.Core` | `MIT` | Yes | SQLite symbol graph storage |
| `System.CommandLine` | `3.0.1` | `Subcore.Cli` | `MIT` | Yes | CLI argument parsing |
| `Microsoft.Extensions.Hosting` | `10.0.16` | `Subcore.Mcp` | `MIT` | Yes | Generic host for MCP server |
| `ModelContextProtocol` | `2.4.1` | `Subcore.Mcp` | `Apache-2.0` | Yes | Permissive; compatible with MIT |
| `Krafs.Rimworld.Ref` | `1.7.5028` | `Subcore.Link` | Ludeon Ref (`LICENSE.md`) | **No** (`ExcludeAssets="runtime"`) | Build-time reference assemblies only; owned by Ludeon Studios, licensed for reference purposes |
| `Microsoft.NET.Test.Sdk` | `18.13.0` | `Subcore.Tests`, `Harmony3Facts` | `MIT` | No (test-only) | Test runner infrastructure |
| `NUnit` | `4.6.1` | `Subcore.Tests`, `Harmony3Facts` | `MIT` | No (test-only) | Test framework |
| `NUnit3TestAdapter` | `6.4.0` | `Subcore.Tests`, `Harmony3Facts` | `MIT` | No (test-only) | Test adapter |

**Audit result:** **Zero copyleft (GPL/AGPL/LGPL) conflicts.** Every shipped dependency is permissive (`MIT` or `Apache-2.0`), and `Krafs.Rimworld.Ref` is strictly build-time (`ExcludeAssets="runtime"`) with no game binaries or symbols (`<DebugType>none</DebugType>`) redistributed in `Subcore.Link`.

### 1.2 Why GPL-3.0 Is Explicitly Avoided for `Subcore.Link`

`Subcore.Link` compiles against `Krafs.Rimworld.Ref` and loads inside the proprietary RimWorld process (`Assembly-CSharp.dll`, `Waylith`, etc.) at runtime. Licensing `Subcore.Link` under GPL-3.0 would create a direct copyleft conflict:
- GPL-3.0 requires derivative/combined works linked in the same process to be distributable under GPL-3.0-compatible terms, which proprietary RimWorld assemblies cannot satisfy.
- Ludeon's EULA Derivative Licence prohibits redistributing substantial parts of the game software or imposing incompatible terms on mods/plugins interacting with the game.

A permissive license avoids any linking or redistribution conflict.

### 1.3 Decision: MIT License (with Apache-2.0 Trade-Off Comparison)

**Decision:** License both **Subcore** (`subcore`, `subcore-mcp`, `Subcore.Core`) and **`Subcore.Link`** under the **MIT License**.

**Rationale:**
- **Ecosystem alignment:** The .NET runtime/libraries, `Lib.Harmony`, `ICSharpCode.Decompiler`, and the overwhelming majority of open-source RimWorld mods use the MIT License.
- **Zero friction for modders:** Modders and tool authors can fork, embed, or build custom tooling on top of Subcore or `Subcore.Link` without patent-clause legal review or `NOTICE` file propagation overhead.
- **Apache-2.0 trade-off:** Apache-2.0 offers an explicit patent grant and retaliation clause (and is already used by `ModelContextProtocol` `2.4.1`, which is compatible with an MIT-licensed `subcore-mcp`). However, Apache-2.0 requires downstream redistributors to carry a `NOTICE` file and document modified files, adding boilerplate for small mod/tool forks without practical benefit for a RimWorld dev CLI. MIT is therefore preferred for simplicity.

### 1.4 Mandatory Ludeon EULA Non-Endorsement Disclaimer & Local Decompilation Rules

Under Ludeon Studios' `EULA.txt` (lines 30–34 covering tools, plugins, and mods; also summarized in [`eng-925-assemblies-and-decompiling.md`](eng-925-assemblies-and-decompiling.md#legal-may-subcore-decompile-locally)):

1. **Non-endorsement disclaimer:** Public documentation, release READMEs, and scaffolded mod templates must carry the non-endorsement notice stating that RimWorld is a trademark of Ludeon Studios and that Subcore (and generated mods) are unofficial community creations not affiliated with, endorsed by, or supported by Ludeon Studios (already emitted in [`ModScaffoldGenerator.cs`](../../src/Subcore.Core/Scaffold/ModScaffoldGenerator.cs#L15-L16) and [`ModAdoptService.cs`](../../src/Subcore.Core/Scaffold/ModAdoptService.cs#L624)).
2. **Local decompilation boundary:** The EULA permits decompiling game resources locally for learning or as a reference for a Mod, and forbids redistributing game code or assets. Subcore must only decompile on the user's machine into a local cache outside the repository, never commit or package decompiled source or game DLLs, and build CI/releases strictly against `Krafs.Rimworld.Ref`.

---

## 2. Steam Workshop Uploading in v1.0.0

**Decision:** Keep Steam Workshop uploading **manual in v1.0.0**.

`subcore publish` (`PublishPrepService`) prepares the release end-to-end—running lint/validation, bumping the version, updating the changelog, checking `About/Preview.png` (valid PNG, <= 1 MB), preserving `About/PublishedFileId.txt` when present, building a deterministic release folder/zip, and printing an explicit manual upload checklist for the user.

**Rationale:**
- **Immediate public blast radius:** A mistaken Steam Workshop push is immediately live to all subscribers; keeping a human in the loop for the final upload matches Subcore's safety boundary.
- **SteamCMD credential & 2FA risk:** Automated Workshop uploads via SteamCMD require handling Steam credentials and Steam Guard 2FA tokens in CLI/CI environments and carry a higher risk of accidental destructive overwrites.
- **Post-1.0 path:** Automated Workshop upload (via an explicit opt-in flag) remains a clean post-1.0 enhancement if users request it.

---

## 3. Subcore Link Distribution

**Decision:** Ship `Subcore.Link` **exclusively via `subcore install`** (bundled in the release tarball's `link/` directory alongside `subcore` and `subcore-mcp`). **Do NOT publish `Subcore.Link` on the Steam Workshop for v1.0.0.**

As configured in [`Subcore.Core.csproj`](../../src/Subcore.Core/Subcore.Core.csproj#L21-L26), `Subcore.Link` is built first (`<DebugType>none</DebugType>`, `ExcludeFromSingleFile="true"`) and copied into `link/` (`link/About/About.xml`, `link/LoadFolders.xml`, `link/1.7/Assemblies/Subcore.Link.dll`) next to the CLI and MCP binaries.

**Rationale:**
- **Strictly developer-only & inert by default:** `Subcore.Link` is a local JSON-RPC bridge that does nothing in a normal game session unless `SUBCORE_LINK=1` and `SUBCORE_LINK_SOCKET` are set by `subcore launch` (see [`LinkMarkers.cs`](../../src/Subcore.Link/LinkMarkers.cs#L11-L34) and [`About.xml`](../../src/Subcore.Link/About/About.xml)).
- **Tight protocol coupling:** `LinkMarkers.ProtocolVersion` and `LinkMarkers.LinkVersion` are compiled directly into both `Subcore.Core` and `Subcore.Link`. Publishing `Subcore.Link` on the Steam Workshop would cause version skew whenever Steam auto-updates the Workshop item independently of the user's installed `subcore` binary.
- **Player clarity:** Keeping `Subcore.Link` out of the Workshop avoids confusing non-modder players who might subscribe to it expecting gameplay content.
