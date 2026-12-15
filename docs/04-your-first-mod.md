---
description: "Build, validate, spawn, photograph, and hot-reload your first RimWorld 1.7 XML mod in about 10 minutes."
---

# Build your first mod

In about 10 minutes, you are going to build a real RimWorld 1.7 mod from scratch—no C# required, no boilerplate copying, and no staring at a loading screen just to discover a typo.

We are going to make **Trail Rations**: a lightweight, non-rotting travel snack built for long caravan trips. Along the way, you will scaffold a clean mod repo, peek at how vanilla RimWorld builds its own meals, validate your XML in seconds, spawn your snack into a live test game, snap a PNG picture of it, and tweak it live without restarting RimWorld.

Every step below shows the exact terminal command **and** a quick prompt you can hand to your AI assistant if you prefer working through [Working with AI assistants](03-working-with-ai-assistants.md) (in supported AI hosts, you can also run `/tutorial` to walk through this interactively).

## Before you start

Make sure you have completed [Getting started](01-getting-started.md) and run a quick health check:

```bash
subcore doctor
```

Once `subcore doctor` reports your RimWorld 1.7 install, mods folder, and Subcore paths look healthy, you are ready to go.

> **Or ask your AI assistant:** "Run `subcore doctor` and make sure my RimWorld 1.7 setup is ready for a new XML mod."

---

## Step 1: Create the mod folder

Let Subcore scaffold a clean RimWorld 1.7 XML mod repository for you. Swap `YourName` for your own handle:

```bash
subcore new "Trail Rations" --template xml --author YourName
cd TrailRations
```

Subcore creates a new `TrailRations` folder (inside your configured projects directory, or the current folder) and initializes Git for you. Inside, three pieces do the heavy lifting for an XML mod:

- **`About/About.xml`** — Your mod's ID card: its name, author, unique `packageId`, description, and the `1.7` supported version tag.
- **`LoadFolders.xml`** — The version map that tells RimWorld which subfolders (such as `1.7/`) to load when running RimWorld 1.7.
- **`1.7/Defs/`** — The folder where your new XML definitions live.

Subcore also drops a starter `1.7/Defs/ThingDefs_Items/ExampleItem.xml` inside so the repo validates out of the box—you can leave it there or delete it whenever you like.

> **Or ask your AI assistant:** "Create a new RimWorld 1.7 XML mod called Trail Rations with my author name."

---

## Step 2: Peek at how RimWorld makes a meal

You never have to guess how RimWorld structures an item. Subcore indexes the game's own XML **Defs** (the data blueprints RimWorld uses for items, meals, buildings, pawns, and recipes) so you can look up a vanilla example in a second:

```bash
subcore def find "MealSimple"
subcore def show MealSimple
```

Want to see just the tags `MealSimple` declares itself—without all the inherited defaults expanded? Add `--raw`:

```bash
subcore def show MealSimple --raw
```

You will see something like this:

```xml
<ThingDef ParentName="MealCooked">
  <defName>MealSimple</defName>
  <label>simple meal</label>
  <description>A simple meal quickly cooked from one main ingredient.</description>
  <graphicData>
    <texPath>Things/Item/Meal/Simple</texPath>
    <graphicClass>Graphic_MealVariants</graphicClass>
  </graphicData>
  <statBases>
    <MarketValue>15</MarketValue>
    <WorkToMake>300</WorkToMake>
    <Nutrition>0.9</Nutrition>
  </statBases>
  ...
</ThingDef>
```

Notice the five building blocks that matter most right now:

- **`ParentName`** — Inheritance! Instead of writing 40 lines of boilerplate (stack limits, haulability, food category, hit points), your item inherits all of that from a shared parent `Def` so you only write what is different.
- **`defName`** — The item's unique internal ID (no spaces). RimWorld and other mods use this to look it up.
- **`label`** — The short display name players see in-game (usually lowercase—RimWorld capitalizes it automatically in UI headers).
- **`description`** — The flavor text shown in the inspect card.
- **`statBases`** — Core numbers like `MarketValue`, `Mass`, `DeteriorationRate`, and `Nutrition`.

Bonus discovery: if you run `subcore def show MealSurvivalPack --raw`, you will notice packaged survival meals inherit from `ParentName="MealBase"` instead of `MealCooked`. `MealBase` leaves out the rot component, which is why survival meals never spoil—and why our Trail Rations will inherit from `MealBase` too!

> **Or ask your AI assistant:** "Look up RimWorld's `MealSimple` and `MealSurvivalPack` defs and show me the key tags I need for a non-rotting travel snack."

---

## Step 3: Write your custom item

Create a new file at `1.7/Defs/ThingDefs_Items/TrailRations.xml` inside your `TrailRations` folder and paste in the following XML:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Defs>
  <ThingDef ParentName="MealBase">
    <defName>TrailRations_Packet</defName>
    <label>trail rations</label>
    <description>A compact, sealed pouch of dried fruit, roasted nuts, and hardtack. Light to pack and never rots—made for long caravan marches.</description>
    <graphicData>
      <texPath>Things/Item/Meal/SurvivalPack</texPath>
      <graphicClass>Graphic_MealVariants</graphicClass>
    </graphicData>
    <statBases>
      <MarketValue>18</MarketValue>
      <Mass>0.2</Mass>
      <DeteriorationRate>0.25</DeteriorationRate>
      <Nutrition>0.8</Nutrition>
    </statBases>
    <ingestible>
      <preferability>MealSimple</preferability>
      <ingestEffect>EatVegetarian</ingestEffect>
      <ingestSound>Meal_Eat</ingestSound>
    </ingestible>
  </ThingDef>
</Defs>
```

Two small habits here will save you headaches on every mod you ever make:

1. **Prefix your `defName`.** Naming it `TrailRations_Packet` instead of `Rations` guarantees it will never clash with another mod that happens to add its own rations.
2. **Reuse a vanilla texture while prototyping.** Pointing `<texPath>` at `Things/Item/Meal/SurvivalPack` gives you a crisp in-game sprite immediately—you can drop custom art into `1.7/Textures/` later once the stats feel right.

> **Or ask your AI assistant:** "Create `1.7/Defs/ThingDefs_Items/TrailRations.xml` for `TrailRations_Packet` inheriting from `MealBase`, lightweight (`Mass` 0.2), non-rotting, with `MarketValue` 18 and `Nutrition` 0.8."

---

## Step 4: Catch typos before launching

Never spend a minute waiting for RimWorld to boot just to find a misspelled XML tag. Run Subcore's preflight check right in your terminal:

```bash
subcore check --preflight
```

Under the hood, `--preflight` runs both of these checks (which you can also call on their own anytime):

```bash
subcore def check
subcore lint
```

In a couple of seconds, Subcore checks:

- **XML syntax and real RimWorld C# schemas** — Catches typos like `<Nutrtion>` or wrong value types by checking every tag against RimWorld 1.7's actual C# fields.
- **Broken references** — Confirms `ParentName="MealBase"`, `EatVegetarian`, and `Meal_Eat` actually exist.
- **Mod hygiene and metadata** — Flags duplicate `defName`s, missing `1.7` version tags, or leftover template placeholders (if you literally used `--author YourName`, `subcore lint` will even politely remind you to replace the placeholder text in `About/About.xml`!).

If `subcore check --preflight` reports zero errors, your mod is ready for RimWorld.

> **Or ask your AI assistant:** "Run `subcore check --preflight` on Trail Rations and fix any errors or warnings it finds."

---

## Step 5: Launch a clean test game and spawn it

Now for the fun part. Deploy your mod and boot an isolated RimWorld 1.7 test game with one command:

```bash
subcore deploy --launch
```

Subcore copies your mod into the game's mods folder and starts a clean test profile with a test map loaded—leaving your personal RimWorld saves and mod list completely untouched (see [Configuration and safety](07-configuration-and-safety.md) for how isolated profiles work).

Once the test game is up, spawn a stack of your brand-new snack right onto the map:

```bash
subcore link spawn TrailRations_Packet --count 5
```

Check the log to confirm your mod loaded cleanly with zero errors:

```bash
subcore log
```

Want to see what your new item looks like without even switching windows? Ask Subcore to render a crisp PNG preview straight from the running game:

```bash
subcore capture def TrailRations_Packet --out trail-rations.png
```

Open `trail-rations.png`—that is your custom RimWorld 1.7 item, rendered live by the game engine!

> **Or ask your AI assistant:** "Deploy and launch Trail Rations, spawn 5 `TrailRations_Packet` on the map, check `subcore log` for errors, and render a PNG preview with `subcore capture def`."

---

## Step 6: Change something live (no restart!)

Decided `0.8` nutrition is a little skimpy for a mountain caravan? Keep the test game running, open `1.7/Defs/ThingDefs_Items/TrailRations.xml`, and bump `<Nutrition>` from `0.8` to `1.0` (or tweak `<description>` to mention extra trail mix).

Save the file, then push the change straight into the running RimWorld instance:

```bash
subcore deploy --hot
```

(`subcore deploy --hot` copies your updated XML and triggers a live hot reload automatically. If your files are already deployed, `subcore link reload-xml` runs the reload step directly.)

Verify that the live game immediately picked up your edit:

```bash
subcore link def TrailRations_Packet --field statBases
```

You should see `Nutrition: 1` right there in the running game—no restart, no waiting through startup. That fast edit-and-verify loop is what makes balancing a mod genuinely enjoyable.

When you are done experimenting, cleanly close the test game:

```bash
subcore stop
```

> **Or ask your AI assistant:** "Bump `TrailRations_Packet` nutrition to `1.0`, hot-reload it with `subcore deploy --hot`, verify the new value via `subcore link def`, and then stop the test game."

---

## Where to go from here

You just went from an empty directory to a validated, live-tested, hot-reloaded RimWorld 1.7 mod. Here is a quick rule of thumb as your ideas grow:

- **Stay in XML Defs (`1.7/Defs/`)** for new items, meals, weapons, apparel, buildings, research projects, or crafting recipes that use vanilla mechanics—for example, try adding a `RecipeDef` so colonists can cook Trail Rations at a stove!
- **Use XML Patches (`1.7/Patches/`)** when you want to tweak an existing vanilla or DLC `Def` (like changing the stack limit of pemmican) using `PatchOperation` rules instead of copying the whole vanilla file.
- **Step up to C# (`subcore new ... --template csharp`)** only when you need custom per-tick behavior, saved state, or custom UI (`ThingComp`, `MapComponent`, `JobDriver`) that XML cannot express.
- **Reach for Harmony 3.0 (`--template harmony`)** as a last resort when you need to alter vanilla C# methods that have no `Def` field or comp hook.

Ready to level up? Pick your next stop:

- [Complete guide](02-complete-guide.md) — Tour every Subcore capability, from XML patches and C# inspection to Harmony 3.0 and publishing.
- [Live testing and debugging](05-live-testing-and-debugging.md) — Go deeper on `subcore link`, `subcore capture`, live inspection, and C# hot reload.
- [Scenarios and compatibility](06-scenarios-and-compatibility.md) — Automate deterministic test scenarios and verify compatibility across modlists.
- [Command cheat sheet](08-command-cheat-sheet.md) — Keep every `subcore` command at your fingertips.
- [Troubleshooting](09-troubleshooting.md) — Quick fixes if a launch, log, or hot reload ever surprises you.
