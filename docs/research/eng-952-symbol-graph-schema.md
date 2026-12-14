# ENG-952: Symbol Graph SQLite Schema and Core Index Contracts

Linear: [ENG-952](https://linear.app/nmajestic/issue/ENG-952/design-the-symbol-graph-schema) · Milestone v0.5.0

## Overview

Subcore indexes RimWorld 1.7 managed assemblies and mod assemblies into SQLite symbol graphs (`symbols.db` per game build and `mods-symbols.db` for local/workshop mods). This separation keeps the immutable per-build game index cacheable across mod edits, while allowing mod assemblies to be re-indexed incrementally per assembly.

Core contracts live in `src/Subcore.Core/Index/`:

- `SymbolId.cs`: Canonical C# XML DocID helpers wrapping `ICSharpCode.Decompiler.Documentation.IdStringProvider`.
- `BuildCache.cs`: Per-build cache path layout under `$XDG_CACHE_HOME/subcore/builds/<buildKey>/`, build key sanitization, `BuildManifest`, and `mods-symbols.db` paths.
- `AssemblyRedirects.cs`: Parses `WaylithClr.AssemblyNameRedirects` from `RimWorld.runtimeconfig.json` so legacy `UnityEngine.*`, `Unity.*`, `Assembly-CSharp-firstpass`, and prepatcher assembly references resolve to `UnityStubs` / `RimWorldWaylith.PrepatcherCompat` (or are suppressed when empty).
- `SymbolGraphModels.cs`: Immutable row records, string-constant enums, `SourceIndexHandle`, and `ISourceIndexProvider`.
- `SymbolGraphSchema.cs`: Connection management (WAL/NORMAL pragmas, pooling disabled for clean file handle release), DDL initialization, and transactional batch write helpers.

## Cache Layout

```text
$XDG_CACHE_HOME/subcore/
├── builds/
│   └── <buildKey>/                 # e.g. 1.7.5028_rev893__1.7.9833.26819__27117547
│       ├── symbols.db              # Game symbol graph (SQLite, WAL mode)
│       ├── build.json              # BuildManifest (snake_case JSON)
│       ├── index.lock              # FileLock for build indexing
│       ├── source/                 # Decompiled C# source files (ENG-951)
│       └── defs-snapshot/          # Optional Defs snapshot
├── mods-symbols.db                 # Separate mod symbol graph
└── mods-index.lock                 # FileLock for mod indexing
```

Target game assemblies (indexed when present in the game directory):
1. `Assembly-CSharp.dll`
2. `UnityStubs.dll`
3. `RimWorld.dll`
4. `Waylith.dll`
5. `RimWorldWaylith.PrepatcherCompat.dll`
6. `Waylith.Injection.dll`

## Canonical Symbol IDs

All types and members use standard C# XML DocID strings produced by `ICSharpCode.Decompiler.Documentation.IdStringProvider`:

| Kind | Prefix | Example |
|---|---|---|
| Type | `T:` | `T:Verse.Pawn`, `T:System.Collections.Generic.List`1` |
| Method / Constructor | `M:` | `M:Verse.Pawn.Kill(System.Nullable{Verse.DamageInfo},Verse.Hediff)` |
| Field | `F:` | `F:Verse.ThingDef.tradeability` |
| Property | `P:` | `P:Verse.Pawn.Dead` |
| Event | `E:` | `E:Verse.Foo.OnBar` |

**Cross-build stability (v0.9.0 diffing):**
Metadata tokens (`0x0600...`, `0x0400...`) shift whenever Ludeon recompiles `Assembly-CSharp.dll`. DocIDs are derived from namespace, declaring type, member name, generic arity, and parameter type signatures, so unchanged symbols retain identical IDs across game builds. `metadata_token` is still stored as a column for fast intra-build PE metadata lookups, never as a primary key.

## Canonicalized IL Body Hash Specification

`members.il_hash` stores a lowercase hex SHA-256 digest of a method's normalized IL body so v0.9.0 game-build diffing can detect behavioral changes without decompiling every method or triggering false positives from recompiled metadata tokens.

Normalization rules for a method body:

1. **Header & locals:** Include normalized local variable type DocIDs in declaration order and exception handler clauses (`catch` type DocID or `finally`/`fault`/`filter`, with normalized relative offsets).
2. **Opcodes:** Emit the canonical CIL opcode name/value (normalizing short-form branches such as `br.s` -> `br`, `ldarg.0` -> `ldarg 0` or canonical form, etc.).
3. **Metadata token operands:** Resolve `MethodDef`/`MemberRef`/`MethodSpec`/`TypeDef`/`TypeRef`/`TypeSpec`/`FieldDef` tokens to their canonical DocID (applying `AssemblyRedirects` for external references) instead of raw `0x0A...`/`0x06...` tokens.
4. **User string literals (`ldstr`):** Resolve string token to the actual UTF-16 string literal rather than the `#US` heap offset.
5. **Branch targets:** Encode branch targets as relative instruction indices (or normalized byte deltas between canonicalized instructions) rather than raw IL byte offsets that shift when short branches become long branches.
6. **Digest:** Hash the canonical byte stream with SHA-256 and store as 64-character lowercase hex. Abstract/extern/empty-body methods store `NULL`.

## SQLite Schema (Version 1)

Connections open with:
- `PRAGMA journal_mode = WAL;`
- `PRAGMA synchronous = NORMAL;`
- `PRAGMA temp_store = MEMORY;`

### 1. `meta`

Stores schema version and key-value index metadata.

```sql
CREATE TABLE IF NOT EXISTS meta (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
```

- `schema_version` is set to `'1'`.

### 2. `assemblies`

Tracks each indexed managed assembly, its identity (`mvid`, `sha256`), and optional mod package ID.

```sql
CREATE TABLE IF NOT EXISTS assemblies (
    name TEXT PRIMARY KEY,
    version TEXT NOT NULL,
    mvid TEXT NOT NULL,
    sha256 TEXT NOT NULL,
    path TEXT NOT NULL,
    mod_package_id TEXT,
    indexed_at TEXT NOT NULL
);
```

- **Rationale:** `sha256` and `mvid` allow ENG-954 to skip unchanged mod assemblies during incremental re-indexing. `mod_package_id` is `NULL` for game assemblies and populated for mod assemblies in `mods-symbols.db`.

### 3. `types`

Stores all indexed types (classes, structs, interfaces, enums, delegates), hierarchy links, and optional decompiled source spans.

```sql
CREATE TABLE IF NOT EXISTS types (
    id TEXT PRIMARY KEY,
    assembly TEXT NOT NULL,
    namespace TEXT NOT NULL,
    name TEXT NOT NULL,
    full_name TEXT NOT NULL,
    kind TEXT NOT NULL,
    accessibility TEXT NOT NULL,
    is_abstract INTEGER NOT NULL,
    is_sealed INTEGER NOT NULL,
    is_static INTEGER NOT NULL,
    base_type_id TEXT,
    generic_params TEXT NOT NULL,
    declaring_type_id TEXT,
    metadata_token INTEGER NOT NULL,
    source_file TEXT,
    start_line INTEGER,
    end_line INTEGER
);
```

- **Rationale:** `source_file`, `start_line`, and `end_line` start `NULL` after the fast IL indexing pass (ENG-953) and are populated lazily or during full decompilation (ENG-951).

### 4. `type_interfaces`

Many-to-many mapping of types to implemented interfaces.

```sql
CREATE TABLE IF NOT EXISTS type_interfaces (
    type_id TEXT NOT NULL,
    interface_id TEXT NOT NULL,
    PRIMARY KEY (type_id, interface_id)
);
```

- **Rationale:** Normalized join table avoids JSON parsing in SQLite when querying interface implementers (`subtypes` / `implements`).

### 5. `members`

Stores methods, constructors, fields, properties, and events.

```sql
CREATE TABLE IF NOT EXISTS members (
    id TEXT PRIMARY KEY,
    type_id TEXT NOT NULL,
    assembly TEXT NOT NULL,
    kind TEXT NOT NULL,
    name TEXT NOT NULL,
    signature TEXT NOT NULL,
    return_type_id TEXT,
    return_type_name TEXT,
    accessibility TEXT NOT NULL,
    is_static INTEGER NOT NULL,
    is_virtual INTEGER NOT NULL,
    is_override INTEGER NOT NULL,
    is_abstract INTEGER NOT NULL,
    metadata_token INTEGER NOT NULL,
    il_hash TEXT,
    source_file TEXT,
    start_line INTEGER,
    end_line INTEGER
);
```

- **Rationale:** `signature` holds a human-readable signature (using `SymbolId.ShortTypeName`), while `id` holds the exact overload-disambiguated DocID. `il_hash` enables cross-build body diffing.

### 6. `edges`

Directed cross-reference graph between symbols.

```sql
CREATE TABLE IF NOT EXISTS edges (
    source_id TEXT NOT NULL,
    target_id TEXT NOT NULL,
    kind TEXT NOT NULL,
    via_compiler_generated TEXT,
    PRIMARY KEY (source_id, target_id, kind)
);
```

- **Edge kinds (`EdgeKinds`):** `call`, `callvirt`, `delegate`, `override`, `implements`, `field_read`, `field_write`, `type_ref`.
- **Rationale:** `via_compiler_generated` records the compiler-generated state machine / closure class when an iterator (`yield`), `async` method, or lambda is attributed back to its logical user-authored method. Composite PK `(source_id, target_id, kind)` deduplicates repeated calls within the same method body.

### 7. `attributes`

Custom attributes attached to assemblies, types, or members (e.g., `[HarmonyPatch]`, `[StaticConstructorOnStartup]`, `[InjectedField]`).

```sql
CREATE TABLE IF NOT EXISTS attributes (
    target_id TEXT NOT NULL,
    target_kind TEXT NOT NULL,
    attribute_type_id TEXT NOT NULL,
    arguments_json TEXT NOT NULL
);
```

- **Rationale:** Enables attribute-based discovery (such as finding Harmony patches targeting game methods or types with mod-injected fields).

### 8. `sequence_points`

Maps IL offsets of a member to decompiled C# source line/column spans.

```sql
CREATE TABLE IF NOT EXISTS sequence_points (
    member_id TEXT NOT NULL,
    il_offset INTEGER NOT NULL,
    il_end_offset INTEGER NOT NULL,
    start_line INTEGER NOT NULL,
    end_line INTEGER NOT NULL,
    start_col INTEGER NOT NULL,
    end_col INTEGER NOT NULL,
    PRIMARY KEY (member_id, il_offset)
);
```

- **Rationale:** Enables mapping runtime stack-frame IL offsets from RimWorld logs directly to exact decompiled C# lines.

## Indexes and Rationale

```sql
CREATE INDEX IF NOT EXISTS idx_types_name ON types(name COLLATE NOCASE);
CREATE INDEX IF NOT EXISTS idx_types_full_name ON types(full_name COLLATE NOCASE);
CREATE INDEX IF NOT EXISTS idx_types_namespace ON types(namespace COLLATE NOCASE);
CREATE INDEX IF NOT EXISTS idx_types_base ON types(base_type_id);
CREATE INDEX IF NOT EXISTS idx_types_assembly ON types(assembly);
CREATE INDEX IF NOT EXISTS idx_type_interfaces_iface ON type_interfaces(interface_id);
CREATE INDEX IF NOT EXISTS idx_members_type ON members(type_id);
CREATE INDEX IF NOT EXISTS idx_members_name ON members(name COLLATE NOCASE);
CREATE INDEX IF NOT EXISTS idx_members_assembly ON members(assembly);
CREATE INDEX IF NOT EXISTS idx_edges_target_kind ON edges(target_id, kind);
CREATE INDEX IF NOT EXISTS idx_edges_source_kind ON edges(source_id, kind);
CREATE INDEX IF NOT EXISTS idx_attributes_target ON attributes(target_id);
CREATE INDEX IF NOT EXISTS idx_attributes_type ON attributes(attribute_type_id);
```

- `COLLATE NOCASE` on `types.name`, `types.full_name`, `types.namespace`, and `members.name` supports case-insensitive `find` queries without full table scans.
- Covering `(target_id, kind)` and `(source_id, kind)` on `edges` makes both incoming (`callers`, `refs`, `overrides`) and outgoing (`callees`) traversals index-only lookups before joining `members`/`types`.
- `idx_types_assembly` and `idx_members_assembly` accelerate `DeleteAssemblyData` during incremental mod re-indexing.

## ENG-955 Query Coverage Matrix

Every query command in ENG-955 (`subcore src` / `subcore_src`) maps directly to indexed tables:

| ENG-955 Query | Purpose | Primary Tables | Indexes Used |
|---|---|---|---|
| `find` | Search types/members by name, full name, or namespace | `types`, `members` | `idx_types_name`, `idx_types_full_name`, `idx_types_namespace`, `idx_members_name` |
| `callers` | Find methods/constructors calling or referencing a target | `edges`, `members`, `types` | `idx_edges_target_kind` (`target_id`, `kind IN ('call','callvirt','delegate')`), `members.PK` |
| `callees` | Find methods/fields called or referenced by a method | `edges`, `members`, `types` | `idx_edges_source_kind` (`source_id`, `kind IN ('call','callvirt','delegate')`), `members.PK` |
| `refs` | Find all references (calls, field reads/writes, type refs, attributes) | `edges`, `attributes`, `members`, `types` | `idx_edges_target_kind`, `idx_attributes_type` |
| `overrides` | Find overrides/implementations of a virtual/abstract/interface member | `edges`, `members`, `types` | `idx_edges_target_kind` (`kind IN ('override','implements')`) |
| `subtypes` | Find subclasses or interface implementers of a type | `types`, `type_interfaces` | `idx_types_base`, `idx_type_interfaces_iface` |
| `source` | Read decompiled C# source for a type or member (by span) | `types`, `members`, `sequence_points` | `types.PK`, `members.PK`, `sequence_points.PK` |
| `type` | Inspect a type's hierarchy, interfaces, attributes, and members | `types`, `type_interfaces`, `members`, `attributes` | `types.PK` / `idx_types_full_name`, `type_interfaces.PK`, `idx_members_type`, `idx_attributes_target` |
