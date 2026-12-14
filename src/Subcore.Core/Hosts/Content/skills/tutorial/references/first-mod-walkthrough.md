# First Mod Walkthrough & Glossary

Follow this concrete 5-step checklist when teaching a first-time RimWorld modder. Do not dump all concepts up front — introduce each term at the exact step where it is used.

## 5-Step Checklist

### Step 1: Scaffold an XML-Only Mod
- Call `subcore_project(action="new", template="xml")` with a short mod name and author.
- Show the generated layout:
  - `About/About.xml` — mod title, author, package ID, and `supportedVersions` (`1.7`).
  - `LoadFolders.xml` — tells RimWorld which subfolders (`1.7/`) to load for each game version.
  - `1.7/Defs/` — where new XML definitions live.

### Step 2: Inspect a Similar Vanilla Item
- Pick a simple item close to what the user wants (e.g., a meal, melee weapon, or resource).
- Run `subcore_def(action="search", ...)` to find its `defName`, then `subcore_def(action="get", ...)` to view its structure.
- Point out only the essential tags: `defName`, `label`, `description`, `ParentName`, and `statBases`.

### Step 3: Write Your Custom Def
- Create `1.7/Defs/<Category>/<YourItem>.xml` inside `<Defs>...</Defs>`.
- Give it a unique `defName` (e.g., `MyMod_SuperSnack`) so it never collides with vanilla or other mods.
- Inherit from a vanilla `ParentName` (e.g., `MealBase` or `BaseWeapon`) instead of copying dozens of boilerplate fields.

### Step 4: Validate Locally
- Run `subcore_def(action="check")` to verify XML syntax, field names, and `ParentName` / def references.
- Run `subcore_verify(action="lint")` to catch common mod packaging or naming issues before launching RimWorld.
- Fix any reported errors before deploying.

### Step 5: Deploy, Launch, and Spawn
- Run `subcore_dev(action="deploy", launch=true)` and poll `subcore_status(op_id=..., wait_seconds=15)` until `done: true`.
- Check `subcore_log()` for zero errors on your mod.
- Spawn the new item onto the test map with `subcore_link_act(action="spawn")` using your `defName` to confirm it appears and works in-game.

## Plain-Language Glossary (Introduce On Demand)

- **`Def`:** A data blueprint in XML that describes something in RimWorld (an item, building, animal, recipe, or sound) without writing C# code.
- **`defName`:** The unique internal ID RimWorld uses to look up a `Def` (no spaces; prefix with your mod tag to avoid clashes).
- **`ParentName`:** An attribute that copies default fields from a shared base `Def` so your XML only needs to specify what is different.
- **`PatchOperation`:** An XML instruction in `1.7/Patches/` that edits an existing vanilla or mod `Def` in place instead of replacing it.
- **`LoadFolders.xml`:** The version-routing file in your mod root that tells RimWorld which folders to load for 1.7 (and optional DLCs).
