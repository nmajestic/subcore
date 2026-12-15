# RimWorld 1.7 Texture & Sprite Reference

## Vanilla RimWorld Art-Style Guidelines

- **Outlines:** Use bold dark-charcoal outlines (e.g., `#1E1E1E`–`#2B2B2B`) rather than pure `#000000` so sprites blend naturally with terrain and lighting.
- **Shading & Detail:** Favor painterly flat/soft shading with consistent top-left/overhead lighting and low-noise interior detail; avoid photorealistic micro-textures that turn muddy when zoomed out.
- **Silhouette & Perspective:** Design for top-down 3/4 readability at colony zoom so items and buildings remain distinct at a glance.
- **Transparency:** Export as `RGBA32` PNG with a clean transparent background and no stray semi-transparent border pixels.

## Canvas Sizing & Atlas Guidelines

- **Per-Tile Resolution:** Target `128x128` or `256x256` per `1x1` cell for crisp zoom without bloating VRAM (e.g., a `2x1` workbench at `256x128` or `512x256`).
- **Match `drawSize`:** Set `<drawSize>(W, H)</drawSize>` in `graphicData` to match your tile footprint and aspect ratio.
- **Power-of-Two & Atlas Efficiency:** Prefer power-of-two dimensions (`64`, `128`, `256`, `512`) and trim excessive transparent padding; oversized non-POT textures waste atlas space and GPU memory.

## Directional & Mask Naming Table

| Variant | Base Texture | `CutoutComplex` Mask (`_m`) | Notes |
| --- | --- | --- | --- |
| Single (`Graphic_Single`) | `MyThing.png` | `MyThing_m.png` | Red = `color`, Green = `colorTwo` |
| North (`Graphic_Multi`) | `MyThing_north.png` | `MyThing_north_m.png` | Back-facing view |
| South (`Graphic_Multi`) | `MyThing_south.png` | `MyThing_south_m.png` | Front-facing view |
| East (`Graphic_Multi`) | `MyThing_east.png` | `MyThing_east_m.png` | Side view |
| West (`Graphic_Multi`) | `MyThing_west.png` *(optional)* | `MyThing_west_m.png` *(optional)* | Auto-flipped from `_east` if omitted |

## Apparel & Pawn Body-Type Suffixes

Apparel and body-fitted graphics append the pawn's `BodyTypeDef` name before the directional suffix (`<texPath>_<BodyType>_<dir>.png`):

- **Standard Body Types:** `_Male`, `_Female`, `_Thin`, `_Hulk`, `_Fat` (e.g., `MyJacket_Thin_south.png`, `MyJacket_Hulk_east.png`, plus `_m.png` if using `CutoutComplex`).
- **Headgear & Attachments:** Headwear and dynamic pawn attachments are driven by `PawnRenderTree` / `PawnRenderNode` (`subcore_src(action="subtypes", target="Verse.PawnRenderNode")`). Inspect vanilla `ApparelGraphicRecordGetter` or `PawnRenderNodeWorker` via `subcore_src` when adding custom body layers.

## Waylith 1.7 `OnDemand` Residency & Vulkan Filtering

- **Respect `OnDemand` Streaming:** RimWorld 1.7 uses `OnDemand` texture residency for large or infrequently displayed UI/preview art (`subcore_src(action="find", query="OnDemand")`). Do not force eager loads of large textures at startup.
- **Clean Alpha Fringes:** Keep RGB color values clean in `alpha == 0` pixels (or premultiply cleanly) to prevent dark border halos under Vulkan bilinear filtering.
- **Workshop `About/Preview.png`:** Use a 16:9 PNG (e.g., `640x360`) strictly under `1 MB`.

## Verification Checklist

1. **Def & Path Check:** Run `subcore_def(action="check")` to confirm every `<texPath>` resolves and `<graphicClass>` matches the file layout.
2. **Asset Hygiene Lint:** Run `subcore_verify(action="lint")` to validate `About/Preview.png` dimensions/size and mod structure.
3. **In-Game Visual QA:** Deploy with `subcore_dev(action="deploy", launch=true)` (never `-Headless` for visual checks) and capture the rendered asset with `subcore_capture(action="def", ...)`.
4. **Log Diagnostics:** Inspect `subcore_log()` for `[Vulkan]`, `[GraphicsDevice]`, or `[TextureResidency]` warnings.
