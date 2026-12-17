# RimWorld 1.7 UI Patterns & Checklists

## `Rect` Partitioning Pattern

- Start from `DoWindowContents(Rect inRect)` (or `DoSettingsWindowContents(Rect inRect)`).
- Reserve header/footer bands first (`inRect.TopPartPixels(32f)`, `inRect.BottomPartPixels(40f)`), then pass the remaining middle `Rect` to your content or scroll view.
- Inside rows, split horizontally with `row.LeftPart(0.45f)` / `row.RightPart(0.50f)` or `GenUI.Split`.
- Reset `Text.Font` and `Text.Anchor` (and `GUI.color`) after changing them so later widgets do not inherit stale state.

## Scroll-View Height Tracking

- Keep two fields on your `Window` or `Mod`: `private Vector2 scrollPos;` and `private float contentHeight;` (initialized to a small positive value like `100f`).
- Compute `var viewRect = new Rect(0f, 0f, outRect.width - 16f, contentHeight);` (the `16f` reserves scrollbar width).
- Call `Widgets.BeginScrollView(outRect, ref scrollPos, viewRect);`
- Use `Listing_Standard` inside `viewRect` (`listing.Begin(viewRect)`), draw all rows, call `listing.End()`, and update `contentHeight = listing.CurHeight;` (or track `curY` manually for custom rows).
- Always close with `Widgets.EndScrollView();`.

## `ModSettings` Checklist

- Subclass `Verse.ModSettings` and override `ExposeData()` using `Scribe_Values.Look(...)` for every persisted option.
- In your `Verse.Mod` subclass constructor, call `GetSettings<YourSettings>()`.
- Override `SettingsCategory()` to return your mod's display name in Options -> Mod Settings.
- Override `DoSettingsWindowContents(Rect inRect)` using `Listing_Standard` + scroll view if the list can grow.
- Verify in-game: launch with `show_window=true` (a hidden game does not draw its interface), open the window via `subcore_link_act`, capture with `subcore_capture(action="window", ...)`, and check `subcore_log()` for any IMGUI or `GUIUtility` errors.
