# Your First RimWorld 1.7 Mod

This walkthrough mirrors Subcore's `/tutorial` skill: you will create an XML mod, inspect a vanilla item for reference, add your own item, validate it, and spawn it in a live RimWorld 1.7 test map.

## Prerequisites

1. [Install Subcore](install.md) and confirm your setup passes:
   ```bash
   subcore doctor
   ```
2. Open your AI host (Claude Code, Claude Desktop Code tab, Antigravity App, or `agy`) in your RimWorld mods workspace, or run the CLI commands directly below.

---

## Step 1: Scaffold an XML Mod

Create a minimal RimWorld 1.7 XML mod:

```bash
subcore new --template xml --name "My First Mod" --author "YourName"
```

This creates:
- `About/About.xml` — mod title, author, `packageId`, and `supportedVersions` (`1.7`).
- `LoadFolders.xml` — tells RimWorld which folders (`1.7/`) to load for game version 1.7.
- `1.7/Defs/` — where your XML definitions (`Def`s) live.

## Step 2: Inspect a Similar Vanilla Item

Instead of writing XML fields from memory, query RimWorld's vanilla defs using Subcore's def database:

```bash
subcore def search "MealSimple"
subcore def get MealSimple
```

Look at the key tags:
- `defName`: unique internal ID (no spaces; prefix with your mod tag to avoid collisions).
- `ParentName`: inherits defaults from a base `Def` (such as `MealBase` or `BaseWeapon`) so you only write what changes.
- `label`, `description`, and `statBases`: display name, tooltip text, and numeric stats.

## Step 3: Add Your Custom Item

Create `1.7/Defs/ThingDefs_Items/MyMod_SuperSnack.xml`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Defs>
  <ThingDef ParentName="MealBase">
    <defName>MyMod_SuperSnack</defName>
    <label>super snack</label>
    <description>A compact, nutrient-dense ration.</description>
    <statBases>
      <MarketValue>25</MarketValue>
      <Nutrition>1.2</Nutrition>
    </statBases>
  </ThingDef>
</Defs>
```

## Step 4: Check and Lint Before Launching

Catch XML typos, unknown fields, and packaging issues locally in seconds:

```bash
subcore def check
subcore lint
```

Fix any reported errors before launching the game.

## Step 5: Deploy, Launch, and Spawn in RimWorld

Run a full check, deploy to your isolated test profile, and launch RimWorld 1.7 with Subcore Link enabled:

```bash
subcore check
subcore deploy --launch
```

Once the test map finishes loading, spawn your item on the map using Subcore Link (or ask your AI host to spawn `MyMod_SuperSnack`):

```bash
subcore link spawn MyMod_SuperSnack
```

Check `subcore log` to verify zero errors from your mod.

---

## When XML Is Enough vs. C# or Harmony 3.0

- **XML Defs (`1.7/Defs/`):** Use for new items, meals, weapons, apparel, buildings, pawns, or recipes that reuse vanilla behaviors.
- **XML Patches (`1.7/Patches/`):** Use `PatchOperation` rules when modifying existing vanilla or DLC defs without copying or replacing them.
- **C# (`ThingComp`, `MapComponent`, `JobDriver`):** Move to C# only when your mod needs custom per-tick logic, persistent state, or custom UI that XML cannot express.
- **Harmony 3.0:** Last resort—use only when you must alter vanilla C# method behavior that has no comp, def, or virtual hook.
