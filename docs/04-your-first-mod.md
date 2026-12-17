---
title: "Build your first mod"
description: "Build, validate, spawn, photograph, and hot-reload your first RimWorld 1.7 XML mod in about 10 minutes."
sidebar:
  order: 4
  label: Build your first mod
---

This tutorial takes you from an empty folder to a working, live-tested RimWorld 1.7 XML mod in about 10 minutes. You will build **Trail Rations**, a lightweight, non-rotting travel snack for long caravans, while learning Subcore's core workflow: scaffold, inspect vanilla defs, run preflight, spawn in-game, render a PNG preview, and hot-reload an edit without restarting RimWorld.

Every step shows both the exact terminal command and an optional prompt you can hand to your AI assistant (see [Working with AI assistants](03-working-with-ai-assistants.md)). In supported AI hosts, you can also run `/tutorial` to walk through this interactively.

## Before you start

Make sure you have finished [Getting started](01-getting-started.md) and verified your environment:

```bash
subcore doctor
```

Once `subcore doctor` confirms your RimWorld 1.7 install, mods folder, Vulkan setup, and Subcore paths look healthy, you are ready to begin.

> **Or ask your AI assistant:** "Run `subcore doctor` and make sure my RimWorld 1.7 setup is ready for a new XML mod."

## Step 1: Create the mod folder

Open a terminal in the folder where you keep your mods (`~/Projects` is the default projects folder), then scaffold a clean RimWorld 1.7 XML mod repository with `subcore new`. Replace `YourName` with your own handle:

```bash
subcore new "Trail Rations" --template xml --author YourName --dir .
cd TrailRations
```

Subcore creates a `TrailRations` folder in the current directory (leave out `--dir .` to use your configured projects folder instead) and initializes Git for you. Three pieces inside that folder do the main work for an XML mod:

- **`About/About.xml`:** your mod's ID card, holding its name, author, unique `packageId`, description, and `1.7` supported version tag.
- **`LoadFolders.xml`:** the version map telling RimWorld which subfolders (such as `1.7/`) to load for RimWorld 1.7.
- **`1.7/Defs/`:** the folder where your XML definitions live.

Subcore also adds a starter `1.7/Defs/ThingDefs_Items/ExampleItem.xml` so the repository validates cleanly right out of the box. You can keep it as a reference or delete it whenever you like.

> **Or ask your AI assistant:** "Create a new RimWorld 1.7 XML mod called Trail Rations with my author name."

## Step 2: Peek at how RimWorld makes a meal

You never have to guess which tags RimWorld expects. Subcore indexes the game's own XML **Defs** (the data blueprints RimWorld uses for items, meals, buildings, pawns, and recipes) directly from your local install:

```bash
subcore def find "MealSimple"
subcore def show MealSimple
```

`def show` prints the fully merged def with all inherited defaults expanded. To see only the tags `MealSimple` declares itself, add `--raw`:

```bash
subcore def show MealSimple --raw
```

You will see output along these lines:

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

Five tags do almost all the work here:

- **`ParentName`:** inheritance. Instead of writing 40 lines of boilerplate (stack limit, haulability, food category, hit points), your item inherits all of that from a shared parent Def and overrides only what is unique.
- **`defName`:** the unique internal ID (no spaces) that RimWorld and other mods use to reference your item.
- **`label`:** the short display name players see in-game (usually lowercase, because RimWorld capitalizes it automatically in UI headers).
- **`description`:** the flavor text shown on the inspect card.
- **`statBases`:** core numbers such as `MarketValue`, `Mass`, `DeteriorationRate`, and `Nutrition`.

> **Tip:** Run `subcore def show MealSurvivalPack --raw` and compare its `ParentName`. Packaged survival meals inherit from `MealBase` rather than `MealCooked`, because `MealBase` leaves out the rot component. That is why survival meals never spoil, and why Trail Rations will inherit from `MealBase` too.

> **Or ask your AI assistant:** "Look up RimWorld's `MealSimple` and `MealSurvivalPack` defs and show me the key tags I need for a non-rotting travel snack."

## Step 3: Write your custom item

Create `1.7/Defs/ThingDefs_Items/TrailRations.xml` inside your `TrailRations` folder with the following XML:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Defs>
  <ThingDef ParentName="MealBase">
    <defName>TrailRations_Packet</defName>
    <label>trail rations</label>
    <description>A compact, sealed pouch of dried fruit, roasted nuts, and hardtack. Light to pack and never rots, made for long caravan marches.</description>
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

Two small habits here will save you headaches on every future mod:

1. **Prefix your `defName`.** Naming it `TrailRations_Packet` instead of `Rations` ensures it will never collide with another mod that happens to add its own rations.
2. **Reuse a vanilla texture while prototyping.** Pointing `<texPath>` at `Things/Item/Meal/SurvivalPack` gives you a clean in-game sprite right away. You can drop custom artwork into `1.7/Textures/` later once the stats feel right.

> **Or ask your AI assistant:** "Create `1.7/Defs/ThingDefs_Items/TrailRations.xml` for `TrailRations_Packet` inheriting from `MealBase`, lightweight (`Mass` 0.2), non-rotting, with `MarketValue` 18 and `Nutrition` 0.8."

## Step 4: Catch typos before launching

Never wait for RimWorld to boot just to discover a misspelled XML tag. Run Subcore's offline preflight check right in your terminal:

```bash
subcore check --preflight
```

Under the hood, `--preflight` runs both of these checks (which you can also run on their own any time):

```bash
subcore def check
subcore lint
```

In a couple of seconds, Subcore checks:

- **XML syntax and real RimWorld C# schemas:** catches typos like `<Nutrtion>` or mismatched value types by comparing every tag against RimWorld 1.7's actual C# fields.
- **Def references:** confirms `ParentName="MealBase"`, `EatVegetarian`, and `Meal_Eat` exist.
- **Mod hygiene and metadata:** flags duplicate `defName` values, missing `1.7` version tags, or leftover template placeholders (if you literally used `--author YourName`, `subcore lint` will remind you to replace the placeholder text in `About/About.xml`).

Once `subcore check --preflight` reports zero errors, your mod is ready for RimWorld.

> **Or ask your AI assistant:** "Run `subcore check --preflight` on Trail Rations and fix any errors or warnings it finds."

## Step 5: Launch a clean test game and spawn it

Deploy your mod and start an isolated RimWorld 1.7 test game in one command:

```bash
subcore deploy --launch
```

Subcore copies your mod into RimWorld's `Mods/` folder and boots a clean test profile with a test map loaded, leaving your personal saves and everyday mod list untouched (see [Configuration and safety](07-configuration-and-safety.md)).

Once the test game finishes loading, spawn a stack of your snack directly onto the map:

```bash
subcore link spawn TrailRations_Packet --count 5
```

Check the grouped log summary to verify your mod loaded cleanly with zero errors:

```bash
subcore log
```

Want to see what your new item looks like without even opening the game window? Render a PNG preview straight from the running game:

```bash
subcore capture def TrailRations_Packet --out trail-rations.png
```

Open `trail-rations.png`. That is your custom RimWorld 1.7 item rendered directly by the game engine.

> **Or ask your AI assistant:** "Deploy and launch Trail Rations, spawn 5 `TrailRations_Packet` on the map, check `subcore log` for errors, and render a PNG preview with `subcore capture def`."

## Step 6: Edit and hot-reload without restarting

Decided `0.8` nutrition feels a little light for a mountain caravan? Keep the test game running, open `1.7/Defs/ThingDefs_Items/TrailRations.xml`, and change `<Nutrition>` from `0.8` to `1.0`.

Save the file, then push the edit directly into the running RimWorld instance:

```bash
subcore deploy --hot
```

> **Note:** `subcore deploy --hot` copies your updated XML and triggers a live hot reload automatically. If your files are already deployed, `subcore link reload-xml` runs the reload step on its own.

Confirm that the live game picked up your change right away:

```bash
subcore link def TrailRations_Packet --field statBases
```

You should see `Nutrition: 1` immediately in the running game, with no restart and no waiting through startup.

When you are done experimenting, close the test game cleanly:

```bash
subcore stop
```

> **Or ask your AI assistant:** "Bump `TrailRations_Packet` nutrition to `1.0`, hot-reload it with `subcore deploy --hot`, verify the new value via `subcore link def`, and then stop the test game."

## Where to go from here

You just went from an empty folder to a validated, live-tested, hot-reloaded RimWorld 1.7 mod. As your ideas grow, keep this rule of thumb in mind:

- **Stay in XML Defs (`1.7/Defs/`)** for new items, meals, weapons, apparel, buildings, research projects, and crafting recipes that build on vanilla mechanics. A great next exercise is adding a `RecipeDef` so colonists can cook Trail Rations at a stove.
- **Use XML Patches (`1.7/Patches/`)** when tweaking an existing vanilla or DLC Def (such as changing pemmican's stack limit) using `PatchOperation` rules instead of copying vanilla files.
- **Step up to C# (`subcore new ... --template csharp`)** when you need custom per-tick behavior, saved state, or custom UI (`ThingComp`, `MapComponent`, `JobDriver`) that XML cannot express.
- **Reach for Harmony 3.0 (`--template harmony`)** only when you need to change vanilla C# logic that has no Def field or comp hook.

Pick your next guide:

- [The complete guide](02-complete-guide.md): full tour of Subcore from XML patches and C# lookup to Harmony 3.0 and Workshop releases.
- [Live testing and debugging](05-live-testing-and-debugging.md): go deeper on `subcore link`, `subcore capture`, live inspection, C# hot reload, and `.rws` save debugging.
- [Scenarios and compatibility](06-scenarios-and-compatibility.md): automate deterministic test scenarios and verify compatibility across DLC and mod-list profiles.
- [Command cheat sheet](08-command-cheat-sheet.md): keep every `subcore` command and flag within reach.
- [Troubleshooting](09-troubleshooting.md): quick fixes if a launch, log, or hot reload surprises you.
