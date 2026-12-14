# RimWorld 1.7 UI, Windows, and Mod Settings

RimWorld 1.7 renders UI through IMGUI-style immediate-mode calls (`Verse.Widgets`, `Verse.Listing_Standard`, `Verse.Window`, `RimWorld.MainTabWindow`, and `Mod.DoSettingsWindowContents`). Always inspect current 1.7 signatures via `subcore_src` instead of guessing parameter orders.

## Core Types to Inspect First

- `subcore_src(action="type", target="Verse.Widgets")` — buttons, labels, checkboxes, sliders, text fields, and `BeginScrollView` / `EndScrollView`.
- `subcore_src(action="type", target="Verse.Listing_Standard")` — vertical auto-advancing form layout for settings and dialogs.
- `subcore_src(action="subtypes", target="Verse.Window")` — dialog lifecycle (`DoWindowContents`, `InitialSize`, `PreOpen`, `PostClose`) and `RimWorld.MainTabWindow` patterns.
- `subcore_src(action="type", target="Verse.Mod")` — `SettingsCategory()` and `DoSettingsWindowContents(Rect inRect)` entry points.

## Layout & IMGUI Hygiene

- **Partition `Rect`s cleanly:** Slice `inRect` with `TopPartPixels`, `LeftPart`, `ContractedBy`, or `RectDivider` instead of hardcoding magic pixel offsets.
- **Scroll views:** Always pair `Widgets.BeginScrollView(outRect, ref scrollPos, viewRect)` with `Widgets.EndScrollView()` in a `try/finally` or balanced block, and store the measured `viewRect.height` from the previous frame.
- **Repaint vs. layout stability:** Never mutate collection sizes or toggle conditional widgets mid-frame in a way that shifts control IDs between `Layout` and `Repaint` events.
- **Save settings explicitly:** Call `WriteSettings()` or rely on `Mod.DoSettingsWindowContents` lifecycle with `Scribe_Values` in `ModSettings.ExposeData()`.

## Visual Verification

- Open the target window or settings dialog in a running test game via `subcore_link_act`, **then** call `subcore_capture(action="window", ...)` to inspect for overlapping labels, clipped text, or broken scrollbars.

For `Rect` partitioning snippets, scroll-height tracking, and a `ModSettings` checklist, read [references/ui-patterns.md](./references/ui-patterns.md).
