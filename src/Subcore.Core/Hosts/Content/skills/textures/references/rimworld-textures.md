# Texture Files, Names, Masks and Shaders

## Files

- Save as `RGBA32` PNG under `Textures/`. `<texPath>` is relative to `Textures/` and has no extension.
- Background must be fully transparent, with only the antialiased outline edge semi-transparent.

## Graphic classes

| `graphicClass` | Files for `texPath` `X` | Behaviour |
| --- | --- | --- |
| `Graphic_Single` | `X.png` | One sprite |
| `Graphic_Multi` | `X_south.png`, `X_east.png`, `X_north.png` | `_west` is the flipped `_east` unless supplied |
| `Graphic_StackCount` | folder `X/` with `_a`, `_b`, `_c` | `_a` at 1, `_c` at a full stack, `_b` between |
| `Graphic_Random` | folder `X/` with any names | One sprite per thing |
| `Graphic_Cluster` | folder `X/` with any names | Several sprites per cell, for filth |
| `Graphic_Appearances` | folder `X/`, files ending `_Bricks`, `_Planks`, `_Smooth` | Sheet chosen by stuff, for walls |

Animals use `Graphic_Multi` as well, with a separate `Dessicated_X` set named in `dessicatedBodyGraphicData`.

Anything with a `linkType` uses one 4x4 sheet instead of facings. See [map-style.md](./map-style.md).

Terrain uses `<texturePath>` and `<color>` directly in the `TerrainDef`, with no `graphicData`.

With two stack files, the first is used at 1 and the second for everything else.

## Mask names

The suffix depends on the graphic class. A wrong name fails silently and the whole sprite is tinted.

| Class | Sprite | Mask |
| --- | --- | --- |
| `Graphic_Single`, `Graphic_StackCount`, `Graphic_Random` | `X.png` | `X_m.png` |
| `Graphic_Multi` | `X_south.png` | `X_southm.png` |
| `Graphic_Multi` | `X_east.png` | `X_eastm.png` |
| `Graphic_Multi` | `X_north.png` | `X_northm.png` |

Directional masks have **no underscore before the `m`**. `X_south_m.png` is never loaded.

## Mask colours

Masks need `<shaderType>CutoutComplex</shaderType>` and the same canvas size as the sprite.

| Mask colour | Effect |
| --- | --- |
| `#ff0000` | Multiply by `color` (the stuff colour) |
| `#00ff00` | Multiply by `colorTwo` |
| `#000000` | Keep the sprite's own colour |
| `#700000` | Partial tint, for neutral props that should sit with the stuff |

- Fill the mask background red and paint exceptions black. Reuse the same shape as the sprite, corner radius included, or a bright seam appears.
- Everything made of the stuff is red: the body, legs, top and front face. Parts with their own fixed colour are black. `#700000` is for papers, pale metal and similar grey props, never for wood.
- Soft shadows stay in the red area.
- Extend a black area under the prop's own outline, about 1 px past its fill.

## Shaders

| Subject | `shaderType` |
| --- | --- |
| Most things, untinted or tinted whole | `Cutout` (default) |
| Tinted with untinted parts | `CutoutComplex` |
| Plants | `CutoutPlant` |
| Filth, soft-edged overlays, glass | `Transparent` |
| Bullets and shells | `TransparentPostLight` |
| Glows, drawn on black | `MoteGlow` |
| Smoke and dust | `Mote` |

## Worn apparel

- Files are `<wornGraphicPath>_<BodyType>_<dir>.png` for `Male`, `Female`, `Thin`, `Fat` and `Hulk`. That is 15 files.
- Gear whose last layer is `Overhead` or `EyeCover`, and packs, drop the body type: `<wornGraphicPath>_<dir>.png`.
- Worn gear is tinted whole by default. To use a mask, set `<useWornGraphicMask>true</useWornGraphicMask>` in `<apparel>` and add `_southm`, `_eastm` and `_northm`.
- The dropped item is a separate 64 px `Graphic_Single`. Its mask is `_m` and needs `CutoutComplex` in the item's `graphicData`.

## Canvas sizes

| Subject | Canvas | `drawSize` |
| --- | --- | --- |
| Stackable item, dropped apparel | 64x64 | 1 |
| Weapon | 128x128 | 1 or more |
| 1x1 building | 64x64 or 128x128 | 1 |
| 2x2 building | 128x128 or 256x256 | 2 |
| 3x1 workbench | 224x96, east 96x224 | (3.5,1.5) |
| Plant | 128x128 | set by `visualSizeRange` |
| Pawn body, head, hair, apparel | 128x128 | 1.5, set by the game |
| Animal | 128x128, large ones 256x256 | per life stage |
| Icon | 128x128 or 64x64 | n/a |
| Wall or fence sheet | 320x320 | n/a |
| Terrain | 1024x1024 | n/a |
| Filth, projectile | 64x64 | 1 |

Vanilla works at about 64 px per cell. Going beyond twice that makes a mod sprite look sharper than everything beside it.

`About/Preview.png` is 16:9, such as 640x360, and under 1 MB.
