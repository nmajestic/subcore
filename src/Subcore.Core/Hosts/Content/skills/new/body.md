# Creating a New RimWorld 1.7 Mod

Scaffold a clean, build-and-deploy-ready RimWorld 1.7 mod repository using `subcore_project` instead of hand-creating boilerplate.

## Choose the Right Template

- `xml`: New items, buildings, recipes, defs, or XPath `Patches/*.xml` only (no C#).
- `csharp`: Custom `ThingComp`, `CompProperties`, `JobDriver`, `Building`, `HediffComp`, `MapComponent`, `GameComponent`, or `Storyteller`.
- `harmony`: Only when altering vanilla logic where no comp, def, or virtual hook exists.

## Scaffold & Generated Layout

Invoke `subcore_project(action="new", name=..., author=..., template=...)` (or `subcore new ...`). Standard generated layout:

- `About/`: `About.xml` with `1.7` metadata (and Harmony dependency/loadAfter for `harmony` template).
- `LoadFolders.xml`: Maps `/` and `1.7/` for RimWorld 1.7.
- `1.7/Defs/` & `1.7/Patches/` & `1.7/Languages/` & `1.7/Textures/`: Versioned content folders.
- `Source/<ModId>/`: `.csproj`, `ModEntry.cs`, and `Directory.Build.props` (`csharp` and `harmony` templates).
- `docs/`: Starlight-ready `index.md` and `guides/getting-started.md`.
- `subcore.json`: Stores `docs_slug` and Subcore project metadata.

## Immediate Verification

After scaffolding, verify the new mod builds, passes lint, and deploys cleanly:
1. Run `subcore_verify(action="lint", mod="<path>")`.
2. Run `subcore_dev(action="build", mod="<path>")` (for C#/Harmony) and `subcore_dev(action="deploy", mod="<path>", launch=true, no_map=true)`.
3. Inspect `subcore_log()` summary to confirm zero load errors.
