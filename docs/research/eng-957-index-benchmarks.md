# ENG-957: Symbol Graph & Decompile Cache Benchmarks

Linear: [ENG-957](https://linear.app/nmajestic/issue/ENG-957/measure-the-index-speed-size-and-token-savings) · Milestone v0.5.0

Measured on 2026-12-14 on Linux x64 (`.NET SDK 10.0.114`) against a real Steam installation of RimWorld `1.7.5028 rev893` (Steam build `27117547`, `Assembly-CSharp` `1.7.9833.26819`, Core + 5 installed DLCs). No decompiled game source is stored in this repository.

## 1. Indexing Speed & Disk Footprint

Build key: `1.7.5028_rev893__1.7.9833.26819__27117547`
Assemblies indexed (6): `Assembly-CSharp`, `UnityStubs`, `RimWorld`, `Waylith`, `RimWorldWaylith.PrepatcherCompat`, `Waylith.Injection`.

| Mode / Stage | Wall Time | Counts |
| --- | ---: | --- |
| Fast lazy build (`subcore index --lazy`: IL index + Core/DLC defs snapshot) | **18.5 s** (18.2 s IL + 0.3 s defs) | 11,356 types, 136,246 members, 743,100 IL edges, 1,582 XML files (6 official mods) |
| Full parallel decompile (`GameDecompiler.DecompileAll`) | **62.0 s** | 10,500 / 10,500 top-level types (**0 failures**), 125,781 member spans, 425,492 IL sequence points |
| **Combined cold full build (`subcore index --force`)** | **80.9 s** | Full symbol graph + all `.cs` files + sequence points + defs snapshot |
| Incremental 1.7 mod index (`subcore index --mods`) | **41.7 s** (first cold scan) | 151 installed/Workshop/Projects mods scanned, 138 active 1.7 mod assemblies indexed |

### Cache Size on Disk

| Artifact | Size on Disk | Notes |
| --- | ---: | --- |
| `symbols.db` | **550 MB** | SQLite WAL graph (11,356 types, 136,246 members, 743,100 edges, 425,492 sequence points) |
| `source/` | **56 MB** | 10,500 decompiled `.cs` files (1 file per top-level type, LF endings) |
| `defs-snapshot/` | **16 MB** | 1,582 vanilla Core + 5 DLC XML files (`About.xml`, `Defs/`, `Patches/`) |
| **Total per build (`subcore index --status`)** | **589.1 MB** (apparent) / **621 MB** (disk blocks) | Older builds preserved across Steam updates; prunable via `subcore index --prune` |

### On-Demand vs. Eager Decompilation Evaluation

- **Auto-index path (MCP cold start):** Uses the **18.5 s** lazy IL-only build (offloaded to an async `op_id` after 3 s so MCP tool calls never time out), combined with ~30 ms per-type on-demand decompilation on `subcore_src(action="source")`.
- **Explicit `subcore index`:** Runs the full **80.9 s** parallel build so every member already has its file, line span, and IL sequence points cached upfront.

## 2. Query Latency & Response Size (`subcore_src`)

Measured over a warm stdio `subcore-mcp` server process against the full RimWorld `1.7.5028` symbol graph (all 8 actions; CLI cold-start adds ~150 ms of `.NET` process startup):

| Action | Sample Query | Warm MCP Latency | Payload Size | Est. Tokens | Total Matches |
| --- | --- | ---: | ---: | ---: | ---: |
| `find` | `target="Pawn", kind="type"` | **133.1 ms** | 2,957 B | ~740 | 732 |
| `type` | `target="Verse.ThingComp"` | **15.3 ms** | 3,005 B | ~752 | 84 members |
| `callers` | `target="Verse.Pawn.Kill"` | **25.1 ms** | 4,339 B | ~1,085 | 57 virtual callers |
| `callees` | `target="Verse.Pawn.Kill"` | **10.5 ms** | 3,429 B | ~858 | 134 callees |
| `refs` | `target="Verse.ThingDef.tradeability", kind="read"` | **14.2 ms** | 3,936 B | ~984 | 29 reads |
| `overrides` | `target="Verse.ThingComp.CompTick"` | **9.3 ms** | 3,129 B | ~783 | 140 overrides |
| `subtypes` | `target="Verse.IExposable", namespace_filter="Verse"` | **29.5 ms** | 3,609 B | ~903 | 397 types (394 class, 3 struct) |
| `source` | `target="RimWorld.StorytellerComp_RandomMain.MakeIntervalIncidents"` | **8.4 ms** | 1,668 B | ~417 | 29 lines |

## 3. Five Sample Questions Spot-Checked on RimWorld 1.7.5028

All five sample symbol names from ENG-957 remain valid in RimWorld `1.7.5028`:

1. **What calls `Pawn.Kill`?** **57** polymorphic virtual callers via overridden base methods `Verse.Thing.Kill` / `Verse.ThingWithComps.Kill` (`RimWorld: 30, Verse: 21, RimWorld.BaseGen: 3, RimWorld.Planet: 1, RimWorld.Utility: 1, _Global: 1`), including lambda attribution (`MechanitorUtility.GetMechGizmos` via `<>c__DisplayClass21_0.<GetMechGizmos>b__3`) and excluding non-virtual `base.Kill()` super-calls from sibling subclasses.
2. **Where is `ThingDef.tradeability` read?** **29** exact IL `field_read` methods (`RimWorld: 25, Verse: 4`), centered on `StockGenerator*`, `TradeUtility.EverPlayerSellable`, `StatWorker.DisplayTradeStats`, `ThingSetMaker_*`, `Thing.ExposeData`, and `ThingDef.ConfigErrors`.
3. **What overrides `ThingComp.CompTick`?** **140** overrides (`RimWorld: 133, Verse: 7`).
4. **Show `StorytellerComp_RandomMain.MakeIntervalIncidents`.** Exact 29-line method body at `Assembly-CSharp/RimWorld/StorytellerComp_RandomMain.cs:17-45`, including the 1.7 space-layer MTB factor and minimum spacing logic.
5. **Which classes implement `IExposable` in the `Verse` namespace?** **397** types across `Verse*` (**394** classes and **3** structs: `Verse: 239, Verse.AI: 110, Verse.AI.Group: 48`; **236** classes + **3** structs directly in `Verse`).

## 4. A/B Token Savings Benchmark (Claude Code)

Same host (`claude 2.1.346`, `claude-opus-5-5`, `--dangerously-skip-permissions --no-session-persistence --output-format json`), answering all five questions above in one session:

- **Arm B (without `subcore_src`):** `--strict-mcp-config` with empty MCP servers, searching and reading the decompiled `~/.cache/subcore/builds/.../source` tree using standard file/grep/shell tools.
- **Arm A v1 (initial `subcore_src`):** Before output-format optimization.
- **Arm A v2 (optimized `subcore_src`):** After excluding non-virtual sibling `base.Method()` edges from polymorphic ancestor callers, stripping the default `Assembly-CSharp/` path prefix, shortening repeated `via base` tags, and emitting a compact 1-line `breakdown` (namespaces, kinds, top base families) on capped responses.

| Metric | Arm B (Plain Grep / Read) | Arm A v1 (Initial `subcore_src`) | Arm A v2 (Optimized `subcore_src`) | Arm A v2 vs. Arm B |
| --- | ---: | ---: | ---: | ---: |
| Wall-clock time | 179.6 s | 50.2 s | **33.6 s** | **5.34x faster** |
| Turns | 7 | 25 | **13** | - |
| Cache-creation + input tokens | 61,185 | 53,491 | **33,132** | **45.8% fewer** |
| Cache-read tokens | 175,129 | 173,220 | **107,412** | **38.7% fewer** |
| Output tokens | 11,009 | 6,703 | **4,268** | **61.2% fewer (2.58x)** |
| New (created + input) + output tokens | 72,194 | 60,194 | **37,400** | **48.2% fewer (1.93x)** |
| **Total tokens processed** | **247,323** | **233,414** | **144,812** | **41.4% fewer (1.71x)** |
| **API cost (USD)** | **$0.7446** | **$0.5966** | **$0.3719** | **50.1% cheaper (2.00x)** |

### Key Takeaways

1. **Output-format tuning mattered enormously:** Adding the 1-line `breakdown` summary on capped queries and compacting per-line locations cut Arm A's turns nearly in half (25 -> 13), cut total tokens by 38% (233k -> 145k), and cut cost by 38% ($0.597 -> $0.372).
2. **Clear win on tokens, cost, latency, and accuracy:** Optimized `subcore_src` beats plain file reading/grep by **41.4% fewer total tokens**, **48.2% fewer incremental + output tokens**, **50.1% lower cost (2.00x)**, and **5.34x faster wall time** (33.6 s vs. 179.6 s), while giving exact IL-derived call graphs (including lambdas and polymorphic overrides) rather than regex/script approximations.
3. **MCP schema footprint remains within budget:** All 5 v0.5.0 tools serialize to **5,823 UTF-8 bytes** (~1,456 tokens, budget < 8,192 bytes) and server instructions to **666 bytes** (~167 tokens, budget < 1,024 bytes). See [eng-945-mcp-schema-budget.md](eng-945-mcp-schema-budget.md).
