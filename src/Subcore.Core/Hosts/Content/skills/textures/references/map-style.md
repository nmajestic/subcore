# Vanilla Style: Terrain, Walls, Effects, World Map

Most of this art breaks the sprite rules on purpose. Read the section for your category. Measured shapes for projectiles, fire, smoke and filth are in [effect-shapes.md](./effect-shapes.md); start from those.

| Category | Canvas | Outline | Edges |
| --- | --- | --- | --- |
| Terrain and floors | 1024x1024 | none | Opaque, tiles on all sides |
| Walls, barricades, fences | 320x320 sheet | black, 2 px | Hard |
| Filth | 64 | none | Soft |
| Bullets, shells | 64 | none | Fading tail |
| Rockets, grenades, thrown weapons | 64 | black, 2 px | Hard |
| Fire | 128 | none | Two flat tones plus a glow |
| Glow motes | 64-256 | none | Drawn on black |
| Smoke, gas, dust | 128 | none | Many faint flat circles |
| World map landmarks | 128-256 | none | Soft, low contrast |

## Terrain and floors

- 1024 px covers 16 cells, so one cell is 64 px. A 512 px file also works if the pattern repeats cleanly.
- Saved without transparency. The left edge must continue into the right edge, and the top into the bottom.
- **Natural ground** is painted in its final colour. It is fine grain lit from above, with rougher and smoother areas, not smooth blotches. Fine noise is correct here and nowhere else.
- **Floors** are near white or grey, and `<color>` in the `TerrainDef` tints them. Wood is (108,78,55) and concrete (140,140,140).
- No landmark details. One odd stone shows up every 16 cells and gives the repeat away.

| Surface | Average colour | Contrast (standard deviation of brightness) |
| --- | --- | --- |
| Soil | `#5d4d3e` | 13 |
| Rich soil | `#493b30` | 10 |
| Gravel | `#5b4a39` | 10 |
| Sand | `#7e6f5b` | 4 |
| Mud, packed dirt | `#4a392e`, `#6b5849` | 5 |
| Ice | `#9ba4ac` | 5 |
| Wood floor, before tint | `#e6e6e6` | 12 |
| Stone tile, before tint | `#a7a7a7` | 20 |
| Carpet, before tint | `#dedede` | 8 |

- Floor patterns use whole cells: tiles 64 px with 4-7 px of grout, planks 32 px wide, bricks 32x16.
- Give each brick or plank its own small change in brightness, a 1 px light top edge and a 1 px dark lower edge.

## Walls and other linked buildings

One square sheet holds 16 tiles, 4 by 4. The tile number is the sum of the linked neighbours: north 1, east 2, south 4, west 8. Number 0 is at the **bottom left**; numbers run left to right, then up.

| Row | Tiles |
| --- | --- |
| Top | 12, 13, 14, 15 |
| Third | 8, 9, 10, 11 |
| Second | 4, 5, 6, 7 |
| Bottom | 0, 1, 2, 3 |

- On a 320 px sheet each tile is 80 px. The game shows only the inner 60 px, x and y 10-70. Continue the art into the 10 px border or seams appear.
- Open sides end in black from the tile edge to 13 px. That leaves the visible 2-3 px outline.

A wall is seen from the south and above, so it has three faces:

| Face | Position on the 80 px tile | Plain grey | Brick |
| --- | --- | --- | --- |
| Top | x 24-56, y 13-45 | `#7f7f7f` | `#666666` with a 3 px rim `#858585` |
| Left and right side | 11 px wide | `#a0a0a0` | `#b4b4b4`, joints `#959595` |
| South front | y 45-67 | `#e8e8e8` | `#f1f1f1`, joints `#c8c8c8` |

- The top is the **darkest** and the front the brightest. Reversing this is the usual mistake.
- A linked side runs to the tile edge. Corners between front and side are cut diagonally, from (24,45) to (13,67).
- Where two arms meet, draw the inner corner too: the front of the west arm meets the side of the south arm on the same diagonal.
- Joints must repeat every 60 px, or a divisor such as 20 or 30, to line up between tiles.
- Keep the centre of the top plain. `CornerFiller` links sample it to fill solid blocks.
- Draw it white and grey; stuff tints it. Walls also need a 64 px menu icon.
- Vanilla walls use `Graphic_Appearances` on a folder, one sheet per stuff look, such as `_Bricks`, `_Planks`, `_Smooth`. Copy `graphicData` and `linkFlags` from the vanilla wall or fence.
- **Natural rock** has the same three faces with wobbly edges: grey top `#808080`, lighter sides `#a8a8a8`, white front, and a 3 px wavy outline.
- **Barricades** are white with grey edge strips and dark corner blocks; see the tile in [effect-shapes.md](./effect-shapes.md). They are 40-50 px wide on the tile, so ground shows around them.
- **Sandbags** are three rows of rounded white bags, about 18x20 px, with grey `#8a8a8a` joints and a shaded lower row.
- **Fences** are posts, 18 px wide, with two rails 12 px wide between them. Along a north-south run only the posts and one rail show, as a single 18 px strip.
- **Conduits** use `Transmitter` links: a grey pipe 15 px wide, `#777777`, lighter in the middle, with a 2 px `#4a4a4a` outline.
- A `_Blueprint_Atlas` is the same sheet as a pale 3 px outline over a faint fill, without faces.

Generate the sheet from a script with one function that takes the four links. Then assemble a small room with a dividing wall and a door gap to check it.

## Filth

- Vanilla has six forms: splatter, grains, pool, bits, sheets and smear. Choose one from [effect-shapes.md](./effect-shapes.md); do not mix them.
- Low contrast against soil and floors. It is dirt, not decoration.
- Three or more variants in one folder for `Graphic_Cluster` or `Graphic_Random`, with `Transparent`.
- Filth that comes in several colours is white and tinted by `<color>`.

## Projectiles

- Point **up**; the game rotates them. Keep them centred left to right.
- Fast rounds and mortar shells have a fading trail and no outline. Slow things you can follow with the eye, such as rockets and grenades, have a black outline.
- One coloured mark at most: the tip, a band or the glow.

## Fire, glow and smoke

- **Fire** is two flat shapes, a light rim and a glow. Draw three variants.
- **Explosions** are three or four nested squares with wobbly edges, from a strong outer colour to a white core.
- **Glow motes** are white or coloured light on solid black, because `MoteGlow` adds them to the scene. Transparent backgrounds are for `Mote` and `Transparent`.
- **Smoke and gas** are dozens of faint flat circles, tinted in the def.
- **Feelings over a pawn's head**, such as hearts and sleep, are one flat muted shape with no outline.

## World map

- **Expanding icons:** see [icon-style.md](./icon-style.md).
- **Objects on a tile:** 64 px. Small white rectangles and circles with a 1 px black outline, like a plan seen from above.
- **Hills:** flat ragged patches of muted brown at half opacity, with a 1 px darker brown edge. Sheets hold 2 by 2 variants.
- **Landmarks:** soft brown or blue-grey shapes, half transparent, no black.
- **Biomes:** 512 px flat tiling colour, medium brightness, almost no detail.
